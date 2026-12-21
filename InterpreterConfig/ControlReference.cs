using System.Xml;
using System.Xml.Linq;

namespace InterpreterConfig;

/// <summary>An argument a code of a control is written with.</summary>
/// <param name="Address">The address, one letter.</param>
/// <param name="Description">What it means.</param>
/// <param name="Unit">What the value means.</param>
public sealed record ReferenceArgument(string Address, string Description, ArgumentUnit Unit = ArgumentUnit.Number);

/// <summary>A code of a control as its programming manual describes it.</summary>
/// <param name="Code">Normalized name (<c>G81</c>, <c>M3</c>).</param>
/// <param name="Group">Modal group of a G code, <see cref="ControlReference.NoGroup"/> for a code without one.</param>
/// <param name="Description">What the code does.</param>
/// <param name="Arguments">The arguments it is written with, in priority order.</param>
public sealed record ReferenceCode(string Code, int Group, string Description, IReadOnlyList<ReferenceArgument> Arguments)
{
  /// <summary>
  /// What the entry is when the reference says it: <see cref="CommandKind.Cycle"/>, <see cref="CommandKind.Address"/>
  /// or <see cref="CommandKind.Word"/>; <c>null</c> for a code (G, M), whose kind is its letter.
  /// </summary>
  public CommandKind? Kind { get; init; }

  /// <summary>Whether it is a cycle called by name with parameters by position (<c>CYCLE81(10, 0, 2, -15)</c>).</summary>
  public bool IsCycle => Kind == CommandKind.Cycle;

  /// <summary>The parameters of a cycle in their order in the call; empty for a code.</summary>
  public IReadOnlyList<ReferenceParameter> Parameters { get; init; } = [];
}

/// <summary>A parameter of a cycle: its place in the call is its place in the list.</summary>
/// <param name="Name">Name of the parameter in the manual (<c>RTP</c>).</param>
/// <param name="Description">What it means.</param>
public sealed record ReferenceParameter(string Name, string Description);

/// <summary>
/// The reference of a control the editor shows: its codes with groups, descriptions and arguments. Read from a file
/// <c>References\&lt;Control&gt;.xml</c> next to the editor; the editor only shows it, the interpreter never reads it.
/// </summary>
/// <remarks>
/// Format, version 1 (the names of elements and attributes never change):
/// <code>
/// &lt;Reference Control="Fanuc" Description="…" FormatVersion="1"&gt;
///   &lt;Group Number="9" Name="09 — постоянные циклы"/&gt;
///   &lt;Code Name="G81" Group="9" Description="Цикл сверления"&gt;
///     &lt;Argument Address="P" Description="пауза на дне, мс" Unit="Milliseconds"/&gt;
///   &lt;/Code&gt;
///   &lt;Cycle Name="CYCLE81" Group="101" Description="Сверление, центрование"&gt;
///     &lt;Parameter Name="RTP" Description="плоскость отвода"/&gt;
///   &lt;/Cycle&gt;
///   &lt;Address Name="IX" Description="X в приращениях"/&gt;
///   &lt;Word Name="TOOL CALL" Group="22" Description="Вызов инструмента"/&gt;
/// &lt;/Reference&gt;
/// </code>
/// A code without <c>Group</c> has no modal group (an M code); <c>Unit</c> is <c>Number</c> when not given. A cycle
/// is called by its name with parameters in brackets; its parameters are listed in the order of the call.
/// <c>Address</c> names an address of letters written with a value (an axis <c>IX</c>, <c>CR=</c>); <c>Word</c> names a
/// command word, also with spaces or a sign (<c>TRANS</c>, <c>TOOL CALL</c>, <c>DR+</c>). They tell the editor where a
/// register of the interpreter belongs. An editor older than <c>Cycle</c>, <c>Address</c> or <c>Word</c> leaves the
/// element out.
/// </remarks>
public sealed class ControlReference
{
  /// <summary>Group of a code without one, of an address or of an unknown code.</summary>
  public const int NoGroup = -1;

  /// <summary>The version of the format this library reads and writes.</summary>
  public const int FormatVersion = 1;

  /// <summary>The folder of the reference files next to the editor.</summary>
  public const string FolderName = "References";

  private readonly Dictionary<string, ReferenceCode> _codes;
  private readonly Dictionary<int, string> _groups;

  private ControlReference(string control, string description, string path, Dictionary<string, ReferenceCode> codes, Dictionary<int, string> groups)
  {
    Control = control;
    Description = description;
    Path = path;
    _codes = codes;
    _groups = groups;
  }

  /// <summary>No reference: the list shows only the commands of the interpreter.</summary>
  public static ControlReference Empty { get; } = new("", "", "", [], []);

  /// <summary>Name of the control (<c>Fanuc</c>); matched against <c>CNCSystem</c> of the <c>.snci</c> file.</summary>
  public string Control { get; }

  /// <summary>What the reference covers, for the menu (<c>Fanuc, фрезерные (0i/30i)</c>).</summary>
  public string Description { get; }

  /// <summary>The file it was read from; empty for <see cref="Empty"/>.</summary>
  public string Path { get; }

  /// <summary>Whether this is <see cref="Empty"/>.</summary>
  public bool IsEmpty => Control.Length == 0;

  /// <summary>Every code of the reference.</summary>
  public IReadOnlyCollection<ReferenceCode> All => _codes.Values;

  /// <summary>Returns a code of the reference, or <c>null</c>.</summary>
  public ReferenceCode? Find(string code) => _codes.GetValueOrDefault(NormalizeWord(code));

  /// <summary>Returns the modal group of a code, or <see cref="NoGroup"/>.</summary>
  public int GroupOf(string code) => Find(code)?.Group ?? NoGroup;

  /// <summary>Returns the arguments of a code, in priority order; empty when it has none.</summary>
  public IReadOnlyList<ReferenceArgument> ArgumentsOf(string code) => Find(code)?.Arguments ?? [];

  /// <summary>Returns the name of a group for the command tree.</summary>
  public string GroupName(int group) => _groups.GetValueOrDefault(group) ?? "без группы";

  /// <summary>The groups of the reference by number.</summary>
  public IReadOnlyDictionary<int, string> Groups => _groups;

  /// <summary>Reads a reference file.</summary>
  /// <exception cref="FormatException">The file breaks the format: the message names the file and the line.</exception>
  public static ControlReference Load(string path)
  {
    XDocument document;
    try
    {
      document = XDocument.Load(path, LoadOptions.SetLineInfo);
    }
    catch (XmlException ex)
    {
      throw new FormatException($"{System.IO.Path.GetFileName(path)}: {ex.Message}", ex);
    }

    string file = System.IO.Path.GetFileName(path);
    XElement root = document.Root!;
    if (root.Name != "Reference")
      throw Error(file, root, "корневой элемент должен быть Reference.");
    if (!int.TryParse((string?)root.Attribute("FormatVersion"), out int version) || version < 1)
      throw Error(file, root, "нет FormatVersion.");
    if (version > FormatVersion)
      throw Error(file, root, $"версия формата {version} новее, чем знает редактор ({FormatVersion}). Обновите редактор.");
    string control = ((string?)root.Attribute("Control") ?? "").Trim();
    if (control.Length == 0)
      throw Error(file, root, "нет Control (имя стойки).");

    var groups = new Dictionary<int, string>();
    foreach (XElement element in root.Elements("Group"))
    {
      if (!int.TryParse((string?)element.Attribute("Number"), out int number) || number < 0)
        throw Error(file, element, "Number группы — целое число от 0.");
      if (!groups.TryAdd(number, ((string?)element.Attribute("Name") ?? "").Trim()))
        throw Error(file, element, $"группа {number} описана дважды.");
    }

    var codes = new Dictionary<string, ReferenceCode>(StringComparer.Ordinal);
    foreach (XElement element in root.Elements("Code"))
    {
      string code = CommandCode.Normalize((string?)element.Attribute("Name") ?? "");
      var (address, value) = CommandCode.Split(code);
      if (!(address is "G" or "M" && value is >= 0) && !CommandCode.IsWord(code))
        throw Error(file, element, $"«{code}» — не код: нужна буква G или M и номер или слово из латинских букв.");

      int group = NoGroup;
      if (element.Attribute("Group") is { } groupAttribute)
      {
        if (!int.TryParse(groupAttribute.Value, out group) || !groups.ContainsKey(group))
          throw Error(file, element, $"{code}: группа «{groupAttribute.Value}» не описана элементом Group.");
      }

      var arguments = new List<ReferenceArgument>();
      foreach (XElement argument in element.Elements("Argument"))
      {
        string letter = ((string?)argument.Attribute("Address") ?? "").Trim().ToUpperInvariant();
        if (!CommandArgument.IsValidAddress(letter))
          throw Error(file, argument, $"{code}: «{letter}» не может быть аргументом (одна латинская буква, кроме G, M, N, O).");
        if (arguments.Any(a => a.Address == letter))
          throw Error(file, argument, $"{code}: аргумент {letter} описан дважды.");
        ArgumentUnit unit = ArgumentUnit.Number;
        if (argument.Attribute("Unit") is { } unitAttribute && !Enum.TryParse(unitAttribute.Value, ignoreCase: false, out unit))
          throw Error(file, argument, $"{code}: неизвестная единица «{unitAttribute.Value}» (Number, Seconds, Milliseconds).");
        arguments.Add(new ReferenceArgument(letter, ((string?)argument.Attribute("Description") ?? "").Trim(), unit));
      }

      if (!codes.TryAdd(code, new ReferenceCode(code, group, ((string?)element.Attribute("Description") ?? "").Trim(), arguments)))
        throw Error(file, element, $"код {code} описан дважды.");
    }

    foreach (XElement element in root.Elements("Cycle"))
    {
      string name = CommandCode.Normalize((string?)element.Attribute("Name") ?? "");
      if (!IsCycleName(name))
        throw Error(file, element, $"«{name}» — не имя цикла: латинские буквы и номер (CYCLE81).");

      int group = NoGroup;
      if (element.Attribute("Group") is { } groupAttribute && (!int.TryParse(groupAttribute.Value, out group) || !groups.ContainsKey(group)))
        throw Error(file, element, $"{name}: группа «{groupAttribute.Value}» не описана элементом Group.");

      var parameters = new List<ReferenceParameter>();
      foreach (XElement parameter in element.Elements("Parameter"))
      {
        string parameterName = ((string?)parameter.Attribute("Name") ?? "").Trim();
        if (parameterName.Length == 0)
          throw Error(file, parameter, $"{name}: у параметра нет Name.");
        if (parameters.Any(p => string.Equals(p.Name, parameterName, StringComparison.OrdinalIgnoreCase)))
          throw Error(file, parameter, $"{name}: параметр {parameterName} описан дважды.");
        parameters.Add(new ReferenceParameter(parameterName, ((string?)parameter.Attribute("Description") ?? "").Trim()));
      }

      var cycle = new ReferenceCode(name, group, ((string?)element.Attribute("Description") ?? "").Trim(), [])
      {
        Kind = CommandKind.Cycle,
        Parameters = parameters,
      };
      if (!codes.TryAdd(name, cycle))
        throw Error(file, element, $"{name} описан дважды.");
    }

    foreach (XElement element in root.Elements().Where(e => e.Name == "Address" || e.Name == "Word"))
    {
      bool isAddress = element.Name == "Address";
      string name = NormalizeWord((string?)element.Attribute("Name") ?? "");
      if (isAddress ? !IsAddressName(name) : !IsWordName(name))
        throw Error(file, element, isAddress
          ? $"«{name}» — не адрес: латинские буквы (IX, CR)."
          : $"«{name}» — не слово: латинские буквы и цифры, слова через пробел, в конце можно + или − (TOOL CALL, DR+).");

      int group = NoGroup;
      if (element.Attribute("Group") is { } groupAttribute && (!int.TryParse(groupAttribute.Value, out group) || !groups.ContainsKey(group)))
        throw Error(file, element, $"{name}: группа «{groupAttribute.Value}» не описана элементом Group.");

      var entry = new ReferenceCode(name, group, ((string?)element.Attribute("Description") ?? "").Trim(), [])
      {
        Kind = isAddress ? CommandKind.Address : CommandKind.Word,
      };
      if (!codes.TryAdd(name, entry))
        throw Error(file, element, $"{name} описан дважды.");
    }

    return new ControlReference(control, ((string?)root.Attribute("Description") ?? "").Trim(), path, codes, groups);
  }

  /// <summary>
  /// Reads every reference file of a folder. A damaged file is left out and named in <paramref name="errors"/>.
  /// </summary>
  public static List<ControlReference> LoadFolder(string folder, List<string> errors)
  {
    var references = new List<ControlReference>();
    if (!Directory.Exists(folder))
      return references;

    foreach (string path in Directory.EnumerateFiles(folder, "*.xml").Order(StringComparer.OrdinalIgnoreCase))
    {
      try
      {
        ControlReference reference = Load(path);
        if (references.Any(r => string.Equals(r.Control, reference.Control, StringComparison.OrdinalIgnoreCase)))
          errors.Add($"Справочник {System.IO.Path.GetFileName(path)}: стойка {reference.Control} уже есть в другом файле — файл пропущен.");
        else
          references.Add(reference);
      }
      catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
      {
        errors.Add($"Справочник пропущен: {ex.Message}");
      }
    }

    return references;
  }

  /// <summary>
  /// The reference of the control an interpreter is for: the one whose <see cref="Control"/> is written in
  /// <c>CNCSystem</c> of its <c>.snci</c> file (<c>Fanuc (mill)</c> — Fanuc); <c>null</c> when none matches.
  /// </summary>
  public static ControlReference? ForSystem(IEnumerable<ControlReference> references, string? cncSystem) =>
    string.IsNullOrWhiteSpace(cncSystem)
      ? null
      : references
        .Where(r => cncSystem.Contains(r.Control, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(r => r.Control.Length)
        .FirstOrDefault();

  /// <summary>Whether a normalized name can be a cycle: Latin letters and an optional number (<c>CYCLE81</c>, <c>MCALL</c>).</summary>
  public static bool IsCycleName(string name)
  {
    int letters = 0;
    while (letters < name.Length && name[letters] is >= 'A' and <= 'Z')
      letters++;
    return letters >= 2 && name[letters..].All(char.IsAsciiDigit); // one letter and a number is a code (G81), not a cycle
  }

  /// <summary>
  /// The name of a word as the interpreter names its register: upper case, one space between parts, normalized as a
  /// code (<c>tool  call</c> gives <c>TOOL CALL</c>).
  /// </summary>
  public static string NormalizeWord(string name) =>
    CommandCode.Normalize(string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries)));

  /// <summary>Whether a normalized name can be an address: Latin letters only (<c>IX</c>, <c>CR</c>, <c>X</c>).</summary>
  public static bool IsAddressName(string name) => name.Length > 0 && name.All(c => c is >= 'A' and <= 'Z');

  /// <summary>
  /// Whether a normalized name can be a word: parts of Latin letters and digits, the first starting with a letter,
  /// separated by one space, with an optional sign at the end (<c>TRANS</c>, <c>TOOL CALL</c>, <c>R0</c>, <c>DR+</c>).
  /// </summary>
  public static bool IsWordName(string name)
  {
    if (name.Length == 0 || name[0] is not (>= 'A' and <= 'Z'))
      return false;
    string body = name[^1] is '+' or '-' ? name[..^1] : name;
    return body.Length > 0
           && body.Split(' ').All(part => part.Length > 0 && part.All(c => c is >= 'A' and <= 'Z' || char.IsAsciiDigit(c)));
  }

  private static FormatException Error(string file, XElement element, string message) =>
    new($"{file}, строка {((IXmlLineInfo)element).LineNumber}: {message}");
}
