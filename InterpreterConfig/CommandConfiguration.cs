using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace InterpreterConfig;

/// <summary>
/// The execution of one command that differs from the base interpreter.
/// </summary>
public sealed class CommandSetting
{
  /// <summary>Normalized name of the command (<c>G81</c>).</summary>
  public required string Code { get; init; }

  /// <summary>How the command is executed.</summary>
  public ExecutionMode Mode { get; set; } = ExecutionMode.Standard;

  /// <summary>Dwell time in seconds for <see cref="ExecutionMode.Wait"/> with a fixed time.</summary>
  public double WaitSeconds { get; set; }

  /// <summary>
  /// <see cref="ExecutionMode.Wait"/> takes its time from the first time argument of <see cref="Arguments"/> written in
  /// the block, not from <see cref="WaitSeconds"/>.
  /// </summary>
  public bool WaitFromArguments { get; set; }

  /// <summary>
  /// The program <see cref="ExecutionMode.CallProgram"/> calls: its name (<c>O9010</c>, or the file name of a program
  /// without a number), found in the folder <c>Programs</c> next to the interpreter, then in the NC program.
  /// </summary>
  public string Program { get; set; } = "";

  /// <summary>
  /// <see cref="ExecutionMode.CallProgram"/> as a cycle: the program is called at the point of the block and of every
  /// next block with a point, to G80 or G00…G03; the arguments marked <see cref="CommandArgument.Modal"/> are remembered.
  /// </summary>
  public bool CallAsCycle { get; set; }

  /// <summary>Method name for <see cref="ExecutionMode.CallMethod"/>.</summary>
  public string Method { get; set; } = "";

  /// <summary>
  /// File of the logic for <see cref="ExecutionMode.Logic"/>, relative to the folder of the configuration file
  /// (<c>Logic\G4.logic</c>).
  /// </summary>
  public string LogicFile { get; set; } = "";

  /// <summary>The command of the interpreter <see cref="ExecutionMode.Alias"/> executes (<c>G73</c>).</summary>
  public string AliasOf { get; set; } = "";

  /// <summary>Description of a command the user added; empty for a command of the interpreter or the reference of the control.</summary>
  public string Description { get; set; } = "";

  /// <summary>
  /// The arguments of the command in priority order, when they differ from the interpreter (an argument added or a unit
  /// given); empty when the command has the arguments of the interpreter.
  /// </summary>
  public List<CommandArgument> Arguments { get; init; } = [];

  /// <summary>Whether the setting changes nothing: the command is then not stored.</summary>
  public bool IsStandard => Mode == ExecutionMode.Standard && Arguments.Count == 0;

  /// <summary>Returns the first problem of the setting, or <c>null</c> when it is complete.</summary>
  public string? Validate()
  {
    foreach (CommandArgument argument in Arguments)
    {
      if (!CommandArgument.IsValidAddress(argument.Address))
        return $"{Code}: \"{argument.Address}\" is not an argument address (one letter other than G, M, N, O).";
    }

    if (Arguments.GroupBy(a => a.Address).FirstOrDefault(g => g.Count() > 1) is { } twice)
      return $"{Code}: argument {twice.Key} is listed twice.";

    if (Mode != ExecutionMode.CallProgram && Arguments.FirstOrDefault(a => a.Variable != null || a.Required || a.Modal) is { } call)
      return $"{Code}: Variable, Required and Modal of argument {call.Address} are only for the call of a program.";
    if (Mode != ExecutionMode.CallProgram && CallAsCycle)
      return $"{Code}: a call as a cycle is only for the call of a program.";
    if (Arguments.FirstOrDefault(a => a.Variable is { } v && !CommandArgument.IsValidVariable(v)) is { } outside)
      return $"{Code}: the variable of argument {outside.Address} must be a local variable #1…#33, not #{outside.Variable}.";
    if (Arguments.Where(a => a.Variable != null).GroupBy(a => a.Variable).FirstOrDefault(g => g.Count() > 1) is { } same)
      return $"{Code}: arguments {string.Join(", ", same.Select(a => a.Address))} go to the same variable #{same.Key}.";
    if (!CallAsCycle && Arguments.FirstOrDefault(a => a.Modal) is { } modal)
      return $"{Code}: argument {modal.Address} is remembered, but the program is not called as a cycle.";

    return Mode switch
    {
      ExecutionMode.Wait when WaitFromArguments && !Arguments.Any(a => a.IsTime) =>
        $"{Code}: the dwell takes its time from the arguments, but no argument is a time.",
      ExecutionMode.Wait when !WaitFromArguments && !(WaitSeconds > 0) => $"{Code}: the dwell time must be greater than zero.",
      ExecutionMode.CallProgram when string.IsNullOrWhiteSpace(Program) => $"{Code}: the program to call is not set.",
      ExecutionMode.CallMethod when string.IsNullOrWhiteSpace(Method) => $"{Code}: the method is not set.",
      ExecutionMode.Alias when CommandCode.Split(AliasOf) is not (_, { }) =>
        $"{Code}: the command to execute instead (\"{AliasOf}\") must be a code with a number, for example G73.",
      ExecutionMode.Alias when AliasOf == Code => $"{Code}: a command cannot be executed as itself.",
      ExecutionMode.Logic when !IsValidLogicFile(LogicFile) =>
        $"{Code}: the logic file \"{LogicFile}\" must be a path inside the folder of the configuration (Logic\\{Code}.logic).",
      _ => null,
    };
  }

  /// <summary>Whether a logic file is a relative path inside the folder of the configuration.</summary>
  public static bool IsValidLogicFile(string file) =>
    !string.IsNullOrWhiteSpace(file)
    && !Path.IsPathRooted(file)
    && file.IndexOfAny(Path.GetInvalidPathChars()) < 0
    && !file.Replace('/', '\\').Split('\\').Any(part => part is ".." or "");

  /// <summary>The usual logic file of a command: <c>Logic\G4.logic</c>.</summary>
  public static string DefaultLogicFile(string code) => $"Logic\\{code}.logic";
}

/// <summary>
/// Configuration of an interpreter: the commands whose execution differs from the base interpreter.
/// Only the differences are stored; a command without a setting is executed by the base interpreter.
/// </summary>
public sealed class CommandConfiguration
{
  /// <summary>Version of the file format.</summary>
  public const int FormatVersion = 1;

  /// <summary>
  /// Prefix of the name of a register the interpreter creates for a configured command it does not read by itself
  /// (<c>Added M100</c>). The editor does not count such a register as a command of the interpreter.
  /// </summary>
  public const string AddedRegisterPrefix = "Added ";

  /// <summary>Value of the attribute <c>Time</c> of a dwell that takes its time from the arguments.</summary>
  private const string TimeFromArguments = "FromArguments";

  /// <summary>Value of the attribute <c>Call</c> of a program called as a cycle.</summary>
  private const string CallCycle = "Cycle";

  /// <summary>
  /// File name of the configuration next to the <c>.snci</c> file or the interpreter DLL: <c>&lt;name&gt;.commands.xml</c>.
  /// The editor passes the <c>.snci</c>, the interpreter its DLL; both have the name of the project.
  /// </summary>
  public static string FileNameFor(string snciOrLibraryPath) =>
    Path.Combine(Path.GetDirectoryName(snciOrLibraryPath)!, Path.GetFileNameWithoutExtension(snciOrLibraryPath) + ".commands.xml");

  /// <summary>The usual file of the preprocessing of blocks.</summary>
  public const string DefaultPreprocessFile = "Logic\\Preprocess.logic";

  private readonly Dictionary<string, CommandSetting> _settings = new(StringComparer.Ordinal);

  /// <summary>
  /// The logic file of the preprocessing of blocks, relative to the folder of the configuration: it runs on every block
  /// of the NC program before the interpreter reads it. Empty: no preprocessing.
  /// </summary>
  public string PreprocessFile { get; set; } = "";

  /// <summary>Full path of the file of the preprocessing of blocks, or <c>null</c> when there is none.</summary>
  public string? PreprocessPath(string configurationPath) =>
    PreprocessFile.Length == 0 ? null : Path.Combine(Path.GetDirectoryName(configurationPath)!, PreprocessFile.Replace('/', '\\'));

  /// <summary>Settings in program order.</summary>
  public IEnumerable<CommandSetting> Settings => _settings.Values.OrderBy(s => s.Code, Comparer<string>.Create(CommandCode.Compare));

  /// <summary>Returns the setting of a command, or <c>null</c> when it runs as in the base interpreter.</summary>
  public CommandSetting? Find(string code) => _settings.GetValueOrDefault(CommandCode.Normalize(code));

  /// <summary>Stores a setting; a setting that changes nothing removes the difference.</summary>
  public void Set(CommandSetting setting)
  {
    if (setting.IsStandard)
      _settings.Remove(setting.Code);
    else
      _settings[setting.Code] = setting;
  }

  /// <summary>Reads a configuration file. Every problem is an error with its line: nothing is skipped silently.</summary>
  public static CommandConfiguration Load(string path)
  {
    XDocument document = XDocument.Load(path, LoadOptions.SetLineInfo);
    XElement root = document.Root ?? throw new FormatException("The file is empty.");
    if (root.Name != "InterpreterConfiguration")
      throw Error(root, $"The root element must be <InterpreterConfiguration>, not <{root.Name}>.");

    int version = ReadInt(root, "FormatVersion");
    if (version != FormatVersion)
      throw Error(root, $"Format version {version} is not supported (supported: {FormatVersion}).");

    var configuration = new CommandConfiguration();
    foreach (XElement element in root.Elements())
    {
      if (element.Name == "Preprocess")
      {
        if (configuration.PreprocessFile.Length > 0)
          throw Error(element, "<Preprocess> is given twice.");
        string file = Required(element, "File");
        if (!CommandSetting.IsValidLogicFile(file))
          throw Error(element, $"Preprocess: the file \"{file}\" must be a path inside the folder of the configuration (Logic\\Preprocess.logic).");
        configuration.PreprocessFile = file;
        continue;
      }

      if (element.Name != "Command")
        throw Error(element, $"Unknown element <{element.Name}>.");

      CommandSetting setting = ReadCommand(element);
      if (configuration._settings.ContainsKey(setting.Code))
        throw Error(element, $"Command {setting.Code} is configured twice.");

      configuration._settings[setting.Code] = setting;
    }

    return configuration;
  }

  private static CommandSetting ReadCommand(XElement element)
  {
    string code = CommandCode.Normalize(Required(element, "Code"));
    var setting = new CommandSetting { Code = code, Description = element.Attribute("Description")?.Value ?? "" };
    XElement? execution = null;
    foreach (XElement child in element.Elements())
    {
      if (child.Name == "Argument")
      {
        if (execution != null)
          throw Error(child, $"{code}: <Argument> must come before <Execution>.");

        setting.Arguments.Add(new CommandArgument
        {
          Address = Required(child, "Address").ToUpperInvariant(),
          Unit = Parse(child, "Unit", ArgumentUnitNames.Parse),
          Description = child.Attribute("Description")?.Value ?? "",
          Variable = child.Attribute("Variable") != null ? ReadInt(child, "Variable") : null,
          Required = ReadFlag(child, "Required"),
          Modal = ReadFlag(child, "Modal"),
        });
      }
      else if (child.Name == "Execution")
      {
        if (execution != null)
          throw Error(child, $"{code}: <Execution> is given twice.");

        execution = child;
      }
      else
        throw Error(child, $"{code}: unknown element <{child.Name}>.");
    }

    if (execution == null)
    {
      // only the arguments differ: the command is executed by the interpreter
      if (setting.Arguments.Count == 0)
        throw Error(element, $"{code}: <Execution> is missing.");
    }
    else
      ReadExecution(execution, setting);

    if (setting.Validate() is { } problem)
      throw Error(execution ?? element, problem);

    return setting;
  }

  private static void ReadExecution(XElement execution, CommandSetting setting)
  {
    string modeName = Required(execution, "Mode");
    setting.Mode = Parse(execution, "Mode", ExecutionModeNames.Parse);
    switch (setting.Mode)
    {
      case ExecutionMode.Standard:
        throw Error(execution, $"{setting.Code}: the mode {modeName} is not written to the file (it is the absence of <Execution>).");
      case ExecutionMode.Wait:
        if (execution.Attribute("Time") is { } time)
        {
          if (time.Value != TimeFromArguments)
            throw Error(execution, $"{setting.Code}: Time must be \"{TimeFromArguments}\", not \"{time.Value}\".");
          if (execution.Attribute("Seconds") != null)
            throw Error(execution, $"{setting.Code}: a dwell has either Seconds or Time, not both.");

          setting.WaitFromArguments = true;
        }
        else
          setting.WaitSeconds = ReadDouble(execution, "Seconds");
        break;
      case ExecutionMode.CallProgram:
        setting.Program = Required(execution, "Program");
        if (execution.Attribute("Call") is { } call)
          setting.CallAsCycle = call.Value == CallCycle
            ? true
            : throw Error(execution, $"{setting.Code}: Call must be \"{CallCycle}\" (or absent for a single call), not \"{call.Value}\".");
        break;
      case ExecutionMode.CallMethod:
        setting.Method = Required(execution, "Method");
        break;
      case ExecutionMode.Logic:
        setting.LogicFile = Required(execution, "File");
        break;
      case ExecutionMode.Alias:
        setting.AliasOf = CommandCode.Normalize(Required(execution, "Command"));
        break;
    }
  }

  /// <summary>Full path of the logic file of a setting stored in a configuration file.</summary>
  public static string LogicPath(string configurationPath, CommandSetting setting) =>
    Path.Combine(Path.GetDirectoryName(configurationPath)!, setting.LogicFile.Replace('/', '\\'));

  /// <summary>Writes the configuration; an incomplete setting is not written.</summary>
  public void Save(string path)
  {
    if (_settings.Values.Select(s => s.Validate()).FirstOrDefault(p => p != null) is { } problem)
      throw new InvalidOperationException(problem);

    var root = new XElement("InterpreterConfiguration", new XAttribute("FormatVersion", FormatVersion));
    if (PreprocessFile.Length > 0)
    {
      if (!CommandSetting.IsValidLogicFile(PreprocessFile))
        throw new InvalidOperationException($"Предобработка кадров: файл «{PreprocessFile}» должен быть внутри папки настроек.");
      root.Add(new XElement("Preprocess", new XAttribute("File", PreprocessFile)));
    }

    foreach (CommandSetting setting in Settings)
    {
      var command = new XElement("Command", new XAttribute("Code", setting.Code));
      if (setting.Description.Length > 0)
        command.Add(new XAttribute("Description", setting.Description));

      foreach (CommandArgument argument in setting.Arguments)
      {
        var element = new XElement("Argument",
          new XAttribute("Address", argument.Address),
          new XAttribute("Unit", ArgumentUnitNames.ToFileName(argument.Unit)));
        if (argument.Description.Length > 0)
          element.Add(new XAttribute("Description", argument.Description));
        if (argument.Variable is { } variable)
          element.Add(new XAttribute("Variable", variable.ToString(CultureInfo.InvariantCulture)));
        if (argument.Required)
          element.Add(new XAttribute("Required", "true"));
        if (argument.Modal)
          element.Add(new XAttribute("Modal", "true"));
        command.Add(element);
      }

      if (setting.Mode != ExecutionMode.Standard)
        command.Add(WriteExecution(setting));

      root.Add(command);
    }

    var settings = new XmlWriterSettings { Indent = true, IndentChars = "  ", NewLineChars = "\r\n", Encoding = new System.Text.UTF8Encoding(false) };
    string temporary = path + ".tmp";
    using (XmlWriter writer = XmlWriter.Create(temporary, settings))
      new XDocument(new XDeclaration("1.0", "utf-8", null), root).Save(writer);

    File.Move(temporary, path, overwrite: true);
  }

  private static XElement WriteExecution(CommandSetting setting)
  {
    var execution = new XElement("Execution", new XAttribute("Mode", ExecutionModeNames.ToFileName(setting.Mode)));
    switch (setting.Mode)
    {
      case ExecutionMode.Wait when setting.WaitFromArguments:
        execution.Add(new XAttribute("Time", TimeFromArguments));
        break;
      case ExecutionMode.Wait:
        execution.Add(new XAttribute("Seconds", setting.WaitSeconds.ToString("R", CultureInfo.InvariantCulture)));
        break;
      case ExecutionMode.CallProgram:
        execution.Add(new XAttribute("Program", setting.Program));
        if (setting.CallAsCycle)
          execution.Add(new XAttribute("Call", CallCycle));
        break;
      case ExecutionMode.CallMethod:
        execution.Add(new XAttribute("Method", setting.Method));
        break;
      case ExecutionMode.Logic:
        execution.Add(new XAttribute("File", setting.LogicFile));
        break;
      case ExecutionMode.Alias:
        execution.Add(new XAttribute("Command", setting.AliasOf));
        break;
    }

    return execution;
  }

  private static T Parse<T>(XElement element, string attribute, Func<string, T> parse)
  {
    string text = Required(element, attribute);
    try
    {
      return parse(text);
    }
    catch (FormatException ex)
    {
      throw Error(element, ex.Message);
    }
  }

  private static string Required(XElement element, string attribute) =>
    element.Attribute(attribute)?.Value is { Length: > 0 } value
      ? value
      : throw Error(element, $"<{element.Name}> has no attribute {attribute}.");

  private static int ReadInt(XElement element, string attribute) =>
    int.TryParse(Required(element, attribute), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
      ? value
      : throw Error(element, $"{attribute} must be an integer.");

  /// <summary>An optional flag: absent is false; only "true" and "false" are values.</summary>
  private static bool ReadFlag(XElement element, string attribute) => element.Attribute(attribute)?.Value switch
  {
    null or "false" => false,
    "true" => true,
    var other => throw Error(element, $"{attribute} must be \"true\" or \"false\", not \"{other}\"."),
  };

  private static double ReadDouble(XElement element, string attribute) =>
    double.TryParse(Required(element, attribute), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
      ? value
      : throw Error(element, $"{attribute} must be a number with a point (0.5).");

  private static FormatException Error(XElement element, string message) =>
    new(((IXmlLineInfo)element).HasLineInfo() ? $"Line {((IXmlLineInfo)element).LineNumber}: {message}" : message);
}
