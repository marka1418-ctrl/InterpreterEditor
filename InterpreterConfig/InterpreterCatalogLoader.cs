using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Xml.Linq;

namespace InterpreterConfig;

/// <summary>
/// Reads the commands of a .NET interpreter from its DLL without the CAM system: creates the interpreter, lets it
/// create its registers and reads them.
/// </summary>
/// <remarks>
/// The SDK assemblies the interpreter needs are not in its output folder (the CAM system supplies them). They are
/// found through the interpreter's <c>.deps.json</c> in the NuGet cache, then in the folder of the CAM system named by
/// the <c>NCKernelDir</c> environment variable.
/// </remarks>
public static class InterpreterCatalogLoader
{
  private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

  /// <summary>Reads the catalog of the interpreter described by a <c>.snci</c> file.</summary>
  /// <param name="snciPath">The <c>.snci</c> file in the build output folder, next to the DLL.</param>
  public static InterpreterCatalog Load(string snciPath)
  {
    XElement snci = XDocument.Load(snciPath).Root ?? throw new FormatException($"{snciPath} is empty.");
    string dllName = snci.Element("LibraryFileName_Net")?.Value
                     ?? throw new FormatException($"{snciPath}: LibraryFileName_Net is missing (not a .NET interpreter).");
    string entryClass = snci.Element("NetNamespaceClass")?.Value
                        ?? throw new FormatException($"{snciPath}: NetNamespaceClass is missing.");
    string dllPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(snciPath))!, dllName);
    if (!File.Exists(dllPath))
      throw new FileNotFoundException($"The interpreter DLL is not next to the .snci file. Build the interpreter first.", dllPath);

    var context = new InterpreterLoadContext(dllPath);
    try
    {
      // from memory: a DLL loaded from its path stays locked until the context is collected, and the interpreter could
      // not be rebuilt while the editor is open
      using var image = new MemoryStream(File.ReadAllBytes(dllPath));
      Assembly assembly = context.LoadFromStream(image);
      Type entry = assembly.GetType(entryClass, throwOnError: true)!;
      object interpreter = entry.GetMethod("NCT_GetInterface", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null)
                           ?? throw new MissingMethodException(entryClass, "NCT_GetInterface");

      Type type = interpreter.GetType();
      Invoke(interpreter, "CreateRegisters");
      object registers = FindField(type, "_registers").GetValue(interpreter)
                         ?? throw new InvalidOperationException("The interpreter created no register list.");

      var warnings = new List<string>();
      var byName = ReadRegisters(registers);
      var parameters = ReadCommandRegisters(type, byName, warnings);
      return new InterpreterCatalog
      {
        SnciPath = Path.GetFullPath(snciPath),
        Description = snci.Element("Description")?.Value ?? "",
        Commands = MakeCommands(byName.Values, parameters, warnings),
        Methods = ReadMethods(type),
        ParsedCommands = ReadNamed(type, "ParsedCommands"),
        Warnings = warnings,
      };
    }
    finally
    {
      context.Unload();
    }
  }

  private sealed record RegisterData(string Address, string Name, string Comment, bool Modal, double[] Values, string Handler);

  private static Dictionary<string, RegisterData> ReadRegisters(object registers)
  {
    var result = new Dictionary<string, RegisterData>(StringComparer.Ordinal);
    foreach (object register in Items(registers))
    {
      Type type = register.GetType();
      var handler = type.GetProperty("CommandHandler")?.GetValue(register) as Delegate;
      var data = new RegisterData(
        Address: (string?)type.GetProperty("Addr")?.GetValue(register) ?? "",
        Name: (string?)type.GetProperty("Name")?.GetValue(register) ?? "",
        Comment: (string?)type.GetProperty("Comment")?.GetValue(register) ?? "",
        Modal: (bool?)type.GetProperty("Modal")?.GetValue(register) ?? false,
        Values: Items(register).Select(Convert.ToDouble).ToArray(),
        Handler: handler == null ? "" : HandlerName(handler.Method));
      result[data.Name] = data;
    }

    return result;
  }

  /// <summary>A lambda handler such as <c>_ => CmdDwell()</c> is named after the method it calls.</summary>
  private static string HandlerName(MethodInfo method)
  {
    if (!method.Name.StartsWith('<'))
      return method.Name;

    byte[] il = method.GetMethodBody()?.GetILAsByteArray() ?? [];
    for (int i = 0; i + 4 < il.Length; i++)
    {
      if (il[i] is not (0x28 or 0x6F)) // call, callvirt
        continue;

      try
      {
        MethodBase? called = method.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1));
        if (called?.DeclaringType == method.DeclaringType?.DeclaringType || called?.DeclaringType == method.DeclaringType)
          return called!.Name;
      }
      catch (ArgumentException)
      {
        // not a method token: the byte was an operand of another instruction
      }
    }

    return method.Name;
  }

  private static Dictionary<string, IReadOnlyList<CommandParameter>> ReadCommandRegisters(
    Type type, Dictionary<string, RegisterData> registers, List<string> warnings)
  {
    var result = new Dictionary<string, IReadOnlyList<CommandParameter>>(StringComparer.Ordinal);
    if (type.GetProperty("CommandRegisters", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is not IEnumerable list)
    {
      warnings.Add("The interpreter has no CommandRegisters list: the arguments of the commands are not shown.");
      return result;
    }

    foreach (object info in list)
    {
      string register = (string)info.GetType().GetProperty("Register")!.GetValue(info)!;
      if (!registers.ContainsKey(register))
        warnings.Add($"CommandRegisters names the register \"{register}\", which the interpreter does not create.");

      var parameters = new List<CommandParameter>();
      foreach (object parameter in (IEnumerable)info.GetType().GetProperty("Parameters")!.GetValue(info)!)
      {
        string address = (string)parameter.GetType().GetProperty("Address")!.GetValue(parameter)!;
        string argument = (string)parameter.GetType().GetProperty("Register")!.GetValue(parameter)!;
        if (registers.TryGetValue(argument, out RegisterData? data))
          parameters.Add(new CommandParameter(address, data.Comment));
        else
        {
          warnings.Add($"Argument {address} of \"{register}\" names the register \"{argument}\", which the interpreter does not create.");
          parameters.Add(new CommandParameter(address, "?"));
        }
      }

      result[register] = parameters;
    }

    return result;
  }

  /// <summary>Reads the static <c>CallableMethods</c> list of the interpreter: items with Name and Description.</summary>
  private static List<CommandParameter> ReadMethods(Type type) => ReadNamed(type, "CallableMethods");

  /// <summary>
  /// Reads a static list of the interpreter whose items have <c>Name</c> and <c>Description</c>; empty when the
  /// interpreter has no such list. <c>ParsedCommands</c> gives normalized names (<c>CYCLE81</c>).
  /// </summary>
  private static List<CommandParameter> ReadNamed(Type type, string property)
  {
    if (type.GetProperty(property, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is not IEnumerable list)
      return [];

    return list.Cast<object>()
      .Select(m => new CommandParameter(
        property == "ParsedCommands"
          ? CommandCode.Normalize((string)m.GetType().GetProperty("Name")!.GetValue(m)!)
          : (string)m.GetType().GetProperty("Name")!.GetValue(m)!,
        (string?)m.GetType().GetProperty("Description")?.GetValue(m) ?? ""))
      .ToList();
  }

  /// <summary>The kind of the commands of a register by its address: G, M, a letter, or a word (<c>TRANS</c>, <c>CR</c>).</summary>
  public static CommandKind KindOf(string address) => address.ToUpperInvariant() switch
  {
    "G" => CommandKind.G,
    "M" => CommandKind.M,
    { Length: > 1 } => CommandKind.Word,
    _ => CommandKind.Address,
  };

  private static List<CatalogCommand> MakeCommands(
    IEnumerable<RegisterData> registers, Dictionary<string, IReadOnlyList<CommandParameter>> parameters, List<string> warnings)
  {
    var commands = new Dictionary<string, CatalogCommand>(StringComparer.Ordinal);
    foreach (RegisterData register in registers)
    {
      if (register.Address.Length == 0)
        continue; // an argument: shown as a parameter of its command

      if (register.Name.StartsWith(CommandConfiguration.AddedRegisterPrefix, StringComparison.Ordinal))
        continue; // created for the configuration, not a command of the interpreter

      IEnumerable<string> codes = register.Values.Length > 0
        ? register.Values.Select(v => CommandCode.OfRegister(register.Address, true, v))
        : [CommandCode.OfRegister(register.Address, false, 0)];

      foreach (string code in codes)
      {
        var command = new CatalogCommand
        {
          Code = code,
          Kind = KindOf(register.Address),
          Register = register.Name,
          Comment = register.Comment,
          Handler = register.Handler,
          Modal = register.Modal,
          Parameters = parameters.GetValueOrDefault(register.Name) ?? [],
        };

        if (!commands.TryAdd(code, command))
          warnings.Add($"{code} is read by two registers: \"{commands[code].Register}\" and \"{register.Name}\".");
      }
    }

    return commands.Values.OrderBy(c => c.Code, Comparer<string>.Create(CommandCode.Compare)).ToList();
  }

  private static IEnumerable<object> Items(object list)
  {
    Type type = list.GetType();
    int count = (int)type.GetProperty("Count")!.GetValue(list)!;
    PropertyInfo item = type.GetProperties().First(p => p.GetIndexParameters() is [{ ParameterType: var t }] && t == typeof(int));
    for (int i = 0; i < count; i++)
      yield return item.GetValue(list, [i])!;
  }

  private static void Invoke(object target, string method)
  {
    for (Type? type = target.GetType(); type != null; type = type.BaseType)
    {
      if (type.GetMethod(method, AnyInstance | BindingFlags.DeclaredOnly, []) is { } info)
      {
        info.Invoke(target, null);
        return;
      }
    }

    throw new MissingMethodException(target.GetType().Name, method);
  }

  private static FieldInfo FindField(Type type, string name)
  {
    for (Type? current = type; current != null; current = current.BaseType)
    {
      if (current.GetField(name, AnyInstance | BindingFlags.DeclaredOnly) is { } field)
        return field;
    }

    throw new MissingFieldException(type.Name, name);
  }

  /// <summary>
  /// Loads the interpreter and its SDK assemblies in a context of their own, so the editor can read another build later.
  /// </summary>
  internal sealed class InterpreterLoadContext : AssemblyLoadContext
  {
    private readonly string _folder;
    private readonly Dictionary<string, string> _packageAssemblies = new(StringComparer.OrdinalIgnoreCase);

    public InterpreterLoadContext(string dllPath) : base("Interpreter catalog", isCollectible: true)
    {
      _folder = Path.GetDirectoryName(dllPath)!;
      ReadDependencies(Path.ChangeExtension(dllPath, ".deps.json"));
    }

    /// <summary>Names of the assemblies of the .NET runtime: never loaded from a package.</summary>
    private static readonly HashSet<string> RuntimeAssemblies =
      ((AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string) ?? "")
      .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
      .Select(Path.GetFileNameWithoutExtension)
      .ToHashSet(StringComparer.OrdinalIgnoreCase)!;

    protected override Assembly? Load(AssemblyName name)
    {
      // an old package version of a runtime assembly (System.Memory of netstandard) lacks methods of the runtime
      if (RuntimeAssemblies.Contains(name.Name!))
        return null;

      string file = name.Name + ".dll";
      foreach (string candidate in Candidates(name.Name!, file))
      {
        if (File.Exists(candidate))
          return LoadFromAssemblyPath(candidate);
      }

      return null; // framework assemblies come from the default context
    }

    private IEnumerable<string> Candidates(string name, string file)
    {
      yield return Path.Combine(_folder, file);
      if (_packageAssemblies.TryGetValue(name, out string? package))
        yield return package;
      if (Environment.GetEnvironmentVariable("NCKernelDir") is { Length: > 0 } kernel)
        yield return Path.Combine(kernel, file);
    }

    private void ReadDependencies(string depsPath)
    {
      if (!File.Exists(depsPath))
        return;

      string packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
                        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
      using JsonDocument deps = JsonDocument.Parse(File.ReadAllText(depsPath));
      JsonElement root = deps.RootElement;
      if (!root.TryGetProperty("targets", out JsonElement targets) || !root.TryGetProperty("libraries", out JsonElement libraries))
        return;

      foreach (JsonProperty target in targets.EnumerateObject())
      {
        foreach (JsonProperty library in target.Value.EnumerateObject())
        {
          if (!library.Value.TryGetProperty("runtime", out JsonElement runtime) ||
              !libraries.TryGetProperty(library.Name, out JsonElement info) ||
              !info.TryGetProperty("path", out JsonElement path))
            continue;

          foreach (JsonProperty asset in runtime.EnumerateObject())
          {
            string full = Path.Combine(packages, path.GetString()!, asset.Name.Replace('/', Path.DirectorySeparatorChar));
            _packageAssemblies[Path.GetFileNameWithoutExtension(asset.Name)] = full;
          }
        }
      }
    }
  }
}
