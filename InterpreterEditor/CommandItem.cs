using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using InterpreterConfig;

namespace InterpreterEditor;

/// <summary>Whether a command is read by the base interpreter and whether its execution was changed.</summary>
public enum CommandState
{
  /// <summary>Executed by the base interpreter as it is.</summary>
  Standard,
  /// <summary>Executed in another way than in the base interpreter.</summary>
  Changed,
  /// <summary>A code of the reference of the control the base interpreter does not read.</summary>
  NotInInterpreter,
}

/// <summary>What the items of the opened interpreter share.</summary>
public sealed class EditorContext
{
  /// <summary>Folder of the configuration file: logic files are relative to it.</summary>
  public string? ConfigurationFolder { get; set; }

  /// <summary>The actions of the interpreter.</summary>
  public IReadOnlyCollection<string> Methods { get; set; } = [];

  /// <summary>The commands of the interpreter by code: a command can be executed as one of them.</summary>
  public IReadOnlyDictionary<string, CatalogCommand> Commands { get; set; } = new Dictionary<string, CatalogCommand>();

  /// <summary>The programs of the machine in the folder <c>Programs</c> next to the configuration.</summary>
  public InterpreterConfig.Fanuc.Macro.MacroLibrary Programs { get; set; } = InterpreterConfig.Fanuc.Macro.MacroLibrary.Empty;

  /// <summary>The reference of the control: descriptions, groups and arguments of codes, and the codes the interpreter does not read.</summary>
  public ControlReference Reference { get; set; } = ControlReference.Empty;

  /// <summary>
  /// The commands the interpreter reads by itself in <c>TransLine</c> (its <c>ParsedCommands</c> list), by name, with
  /// their descriptions.
  /// </summary>
  public IReadOnlyDictionary<string, string> Parsed { get; set; } = new Dictionary<string, string>();
}

/// <summary>A parameter of a cycle in the card: its place in the call, its name and what it means.</summary>
public sealed record CycleParameterRow(int Position, string Name, string Description);

/// <summary>
/// A command of the list: the command of the base interpreter or a code of the reference it does not read, and its setting.
/// </summary>
public sealed class CommandItem : ObservableObject
{
  private static readonly Brush StandardBrush = Frozen(Color.FromRgb(0x2E, 0x9E, 0x4F));
  private static readonly Brush ChangedBrush = Frozen(Color.FromRgb(0xE0, 0x8A, 0x00));
  private static readonly Brush AbsentBrush = Frozen(Color.FromRgb(0x9A, 0x9A, 0x9A));
  private static readonly Brush ErrorBrush = Frozen(Color.FromRgb(0xD0, 0x30, 0x30));

  private readonly Action _changed;
  private readonly ReferenceCode? _reference;
  private ExecutionMode _mode;
  private string _waitSeconds = "";
  private string _program = "";
  private string _method = "";
  private string _customDescription = "";
  private bool _waitFromArguments;
  private bool _callAsCycle;
  private string _logicFile;
  private string _aliasOf = "";
  private readonly EditorContext _context;
  private readonly List<(string Address, ArgumentUnit Unit)> _defaultArguments;
  private (string Path, DateTime Written, CommandLogic? Logic, string? Error)? _logicCheck;

  /// <summary>Creates the item of a command.</summary>
  /// <param name="code">Normalized name.</param>
  /// <param name="command">The command of the base interpreter, or <c>null</c>.</param>
  /// <param name="setting">The stored setting, or <c>null</c> for the standard execution.</param>
  /// <param name="context">What the items of the interpreter share.</param>
  /// <param name="changed">Called when the user changes the setting.</param>
  public CommandItem(string code, CatalogCommand? command, CommandSetting? setting, EditorContext context, Action changed)
  {
    Code = code;
    Command = command;
    _context = context;
    _changed = changed;
    _logicFile = setting is { Mode: ExecutionMode.Logic } ? setting.LogicFile : CommandSetting.DefaultLogicFile(code);
    _reference = context.Reference.Find(code);
    // the reference knows whether a register of letters is an address (IX) or a word (TOOL CALL, L); a G or M code
    // stays what its letter says
    Kind = _reference?.Kind is { } referenceKind && (command == null || command.Kind is CommandKind.Address or CommandKind.Word)
      ? referenceKind
      : command?.Kind ?? KindOf(code, _reference);
    Group = Kind is CommandKind.G or CommandKind.Cycle or CommandKind.Word ? context.Reference.GroupOf(code) : ControlReference.NoGroup;
    IsCustom = command == null && _reference == null && !context.Parsed.ContainsKey(code);
    if (setting != null)
    {
      _mode = setting.Mode;
      _waitFromArguments = setting.WaitFromArguments;
      _waitSeconds = setting.Mode == ExecutionMode.Wait && !setting.WaitFromArguments
        ? setting.WaitSeconds.ToString("R", CultureInfo.InvariantCulture)
        : "";
      _program = setting.Program;
      _callAsCycle = setting.CallAsCycle;
      _method = setting.Method;
      _customDescription = setting.Description;
      _aliasOf = setting.AliasOf;
    }

    _defaultArguments = DefaultArguments(command?.Parameters ?? []).Select(a => (a.Address, a.Unit)).ToList();
    Arguments = new ObservableCollection<ArgumentItem>(
      setting?.Arguments is { Count: > 0 } stored ? StoredArguments(command?.Parameters ?? [], stored) : DefaultArguments(command?.Parameters ?? []));
    UpdateUsage();
  }

  /// <summary>
  /// The arguments of a command nobody changed: those of the interpreter (with the unit of the reference), then
  /// those of the reference the interpreter does not read.
  /// </summary>
  private IEnumerable<ArgumentItem> DefaultArguments(IReadOnlyList<CommandParameter> interpreter)
  {
    IReadOnlyList<ReferenceArgument> reference = _context.Reference.ArgumentsOf(Code);
    foreach (CommandParameter parameter in interpreter)
    {
      ArgumentUnit unit = reference.FirstOrDefault(f => f.Address == parameter.Address)?.Unit ?? ArgumentUnit.Number;
      yield return new ArgumentItem(parameter.Address, parameter.Description, unit, ArgumentSource.Interpreter, Changed);
    }

    foreach (ReferenceArgument argument in reference.Where(f => interpreter.All(p => p.Address != f.Address)))
      yield return new ArgumentItem(argument.Address, argument.Description, argument.Unit, ArgumentSource.Reference, Changed);
  }

  /// <summary>
  /// The stored list in its order (an argument removed by the user stays removed), then the arguments of the
  /// interpreter it does not name: they are always read.
  /// </summary>
  private IEnumerable<ArgumentItem> StoredArguments(IReadOnlyList<CommandParameter> interpreter, List<CommandArgument> stored)
  {
    IReadOnlyList<ReferenceArgument> reference = _context.Reference.ArgumentsOf(Code);
    bool variablesStored = stored.Any(a => a.Variable != null);
    foreach (CommandArgument argument in stored)
    {
      CommandParameter? own = interpreter.FirstOrDefault(p => p.Address == argument.Address);
      ReferenceArgument? table = reference.FirstOrDefault(f => f.Address == argument.Address);
      if (own != null)
        yield return new ArgumentItem(argument.Address, own.Description, argument.Unit, ArgumentSource.Interpreter, Changed).WithCall(argument, variablesStored);
      else if (table != null && argument.Description.Length == 0)
        yield return new ArgumentItem(argument.Address, table.Description, argument.Unit, ArgumentSource.Reference, Changed).WithCall(argument, variablesStored);
      else
        yield return new ArgumentItem(argument.Address, argument.Description, argument.Unit, ArgumentSource.User, Changed).WithCall(argument, variablesStored);
    }

    foreach (CommandParameter parameter in interpreter.Where(p => stored.All(a => a.Address != p.Address)))
      yield return new ArgumentItem(parameter.Address, parameter.Description, ArgumentUnit.Number, ArgumentSource.Interpreter, Changed);
  }
  /// <summary>
  /// The kind of a command no register reads: a cycle of the reference, or a name of letters and a number that is
  /// not G or M (<c>CYCLE81</c>); otherwise by its first letter.
  /// </summary>
  private static CommandKind KindOf(string code, ReferenceCode? reference)
  {
    if (reference is { IsCycle: true })
      return CommandKind.Cycle;
    return code[0] switch
    {
      'G' when code.Length > 1 && char.IsAsciiDigit(code[1]) => CommandKind.G,
      'M' when code.Length > 1 && char.IsAsciiDigit(code[1]) => CommandKind.M,
      _ when ControlReference.IsCycleName(code) && char.IsAsciiDigit(code[^1]) => CommandKind.Cycle,
      _ => InterpreterCatalogLoader.KindOf(code),
    };
  }

  /// <summary>Normalized name.</summary>
  public string Code { get; }

  /// <summary>Whether it is a cycle called by name with parameters by position.</summary>
  public bool IsCycle => Kind == CommandKind.Cycle;

  /// <summary>Whether the execution can be set: not yet for a cycle, no interpreter takes a setting for one.</summary>
  public bool CanConfigure => !IsCycle;

  /// <summary>The parameters of a cycle from the reference, in the order of the call.</summary>
  public IReadOnlyList<CycleParameterRow> CycleParameters =>
    (_reference?.Parameters ?? []).Select((p, i) => new CycleParameterRow(i + 1, p.Name, p.Description)).ToList();

  /// <summary>Whether the reference describes the parameters of the cycle.</summary>
  public bool HasCycleParameters => _reference is { Parameters.Count: > 0 };

  /// <summary>
  /// A command the interpreter reads by itself in <c>TransLine</c> (its <c>ParsedCommands</c> list): read, although
  /// no register has it.
  /// </summary>
  public bool IsParsed => Command == null && _context.Parsed.ContainsKey(Code);

  /// <summary>Kind of the command.</summary>
  public CommandKind Kind { get; }

  /// <summary>A command the user added: neither the interpreter nor the reference knows it.</summary>
  public bool IsCustom { get; }

  /// <summary>Description of a command the user added.</summary>
  public string CustomDescription
  {
    get => _customDescription;
    set
    {
      if (!Set(ref _customDescription, value))
        return;

      OnPropertyChanged(nameof(Description));
      OnPropertyChanged(nameof(Title));
      _changed();
    }
  }

  /// <summary>Group of a G code in the reference.</summary>
  public int Group { get; }

  /// <summary>The command of the base interpreter, or <c>null</c>.</summary>
  public CatalogCommand? Command { get; }

  /// <summary>The arguments: of the interpreter and added by the user, in priority order.</summary>
  public ObservableCollection<ArgumentItem> Arguments { get; }

  /// <summary>Whether the command has arguments.</summary>
  public bool HasParameters => Arguments.Count > 0;

  /// <summary>Whether the user changed the arguments: added or removed one, changed a unit.</summary>
  public bool ArgumentsChanged =>
    Arguments.Any(a => a.Source == ArgumentSource.User)
    || !Arguments.Select(a => (a.Address, a.Unit)).SequenceEqual(_defaultArguments);

  /// <summary>Whether the list differs from what the interpreter reads by itself, so that it has to be stored.</summary>
  private bool ArgumentsDifferFromInterpreter =>
    Arguments.Any(a => a.Source != ArgumentSource.Interpreter || a.Unit != ArgumentUnit.Number)
    || !Arguments.Select(a => a.Address).SequenceEqual((Command?.Parameters ?? []).Select(p => p.Address));

  /// <summary>Whether there are arguments of the reference: the interpreter reads them once the command is configured.</summary>
  public bool HasReferenceArguments => Arguments.Any(a => a.Source == ArgumentSource.Reference);

  /// <summary>Adds an argument; returns why it cannot be added, or <c>null</c>.</summary>
  public string? AddArgument(string address, string description)
  {
    address = address.Trim().ToUpperInvariant();
    if (!CommandArgument.IsValidAddress(address))
      return "Адрес аргумента — одна латинская буква, кроме G, M, N, O.";
    if (Arguments.Any(a => a.Address == address))
      return $"У {Code} уже есть аргумент {address}.";

    Arguments.Add(new ArgumentItem(address, description.Trim(), ArgumentUnit.Number, ArgumentSource.User, Changed));
    OnPropertyChanged(nameof(HasParameters));
    Changed();
    return null;
  }

  /// <summary>Removes an argument of the reference or added by the user.</summary>
  public void RemoveArgument(ArgumentItem argument)
  {
    if (!argument.IsRemovable || !Arguments.Remove(argument))
      return;

    OnPropertyChanged(nameof(HasParameters));
    Changed();
  }

  /// <summary>
  /// A code the Fanuc macro runner of the interpreter executes (G65, G66, G67): the interpreter lists it in
  /// <c>ParsedCommands</c>, and it is a code of the macro runner.
  /// </summary>
  public bool IsMacroCommand => IsParsed && InterpreterConfig.Fanuc.Macro.MacroRunner.OwnCodes.Contains(Code);

  /// <summary>Whether the command is read by the base interpreter and whether it was changed.</summary>
  public CommandState State =>
    IsMacroCommand || IsParsed ? (_mode != ExecutionMode.Standard || ArgumentsChanged ? CommandState.Changed : CommandState.Standard)
    : Command == null ? CommandState.NotInInterpreter
    : _mode != ExecutionMode.Standard || ArgumentsChanged ? CommandState.Changed
    : CommandState.Standard;

  /// <summary>Colour of the mark in the list.</summary>
  public Brush StateBrush => Problem != null ? ErrorBrush : State switch
  {
    CommandState.Changed => ChangedBrush,
    CommandState.NotInInterpreter when _mode != ExecutionMode.Standard || ArgumentsChanged => ChangedBrush,
    CommandState.NotInInterpreter => AbsentBrush,
    _ => StandardBrush,
  };

  /// <summary>Tooltip of the mark in the list.</summary>
  public string StateText => Problem ?? (State, _mode) switch
  {
    _ when IsCustom => "Своя команда",
    (CommandState.Standard, _) when IsMacroCommand => "Выполняется макрообработкой интерпретатора",
    (CommandState.Standard, _) when IsParsed => "Интерпретатор разбирает команду сам",
    (CommandState.NotInInterpreter, _) when IsCycle => "Интерпретатор не объявил этот цикл (нет в ParsedCommands)",
    (CommandState.NotInInterpreter, ExecutionMode.Standard) => "Интерпретатор не читает эту команду",
    (CommandState.NotInInterpreter, _) => "Команда добавляется настройкой",
    (CommandState.Changed, _) => "Изменено",
    _ => "Стандартно",
  };

  /// <summary>Description of the code: from the reference, otherwise the comment of the register.</summary>
  public string Description =>
    _reference?.Description
    ?? Command?.Comment
    ?? (_context.Parsed.TryGetValue(Code, out string? parsed) && parsed.Length > 0 ? parsed : _customDescription);

  /// <summary>Title of the command in the list.</summary>
  public string Title => Description.Length > 0 ? $"{Code}    {Description}" : Code;

  /// <summary>Description of the register of the base interpreter.</summary>
  public string RegisterText => IsMacroCommand
    ? "нет — команду выполняет макрообработка интерпретатора (вызов макропрограммы)"
    : IsParsed
    ? "нет — интерпретатор разбирает команду сам (TransLine), она объявлена в его списке ParsedCommands"
    : Command == null && IsCycle
    ? "нет — интерпретатор не объявил этот цикл в списке ParsedCommands"
    : Command == null
    ? IsCustom || _mode != ExecutionMode.Standard
      ? "создаётся настройкой — интерпретатор начнёт читать команду после сохранения"
      : "нет — интерпретатор не читает эту команду"
    : $"{Command.Register} — {Command.Comment}{(Command.Modal ? " (модальный)" : "")}";

  /// <summary>Handler of the base interpreter.</summary>
  public string HandlerText => IsMacroCommand ? "макрообработка" : IsParsed ? "разбор в TransLine" : Command == null ? "—" : Command.Handler.Length > 0 ? Command.Handler : "нет (команда читается без действия)";

  /// <summary>Group in the reference.</summary>
  public string GroupText => Kind is CommandKind.G or CommandKind.Cycle or CommandKind.Word && Group != ControlReference.NoGroup ? _context.Reference.GroupName(Group) : "—";

  /// <summary>Text of the "standard" choice.</summary>
  public string StandardText => IsMacroCommand
    ? "Как в интерпретаторе (макрообработка)"
    : IsParsed
    ? "Как в интерпретаторе (разбирает сам)"
    : Command == null
    ? "Не добавлять — интерпретатор эту команду не читает"
    : $"Как в интерпретаторе ({HandlerText})";

  /// <summary>How the command is executed.</summary>
  public ExecutionMode Mode
  {
    get => _mode;
    set
    {
      if (!Set(ref _mode, value))
        return;

      OnPropertyChanged(nameof(IsStandard));
      OnPropertyChanged(nameof(IsDoNothing));
      OnPropertyChanged(nameof(IsWait));
      OnPropertyChanged(nameof(IsCallProgram));
      OnPropertyChanged(nameof(ProgramStatus));
      OnPropertyChanged(nameof(IsCallMethod));
      OnPropertyChanged(nameof(IsLogic));
      OnPropertyChanged(nameof(LogicStatus));
      OnPropertyChanged(nameof(IsAlias));
      OnPropertyChanged(nameof(AliasNote));
      OnPropertyChanged(nameof(IsWaitFixed));
      Changed();
    }
  }

  /// <summary>Choice "as in the interpreter".</summary>
  public bool IsStandard { get => _mode == ExecutionMode.Standard; set { if (value) Mode = ExecutionMode.Standard; } }

  /// <summary>Choice "ignore".</summary>
  public bool IsDoNothing { get => _mode == ExecutionMode.DoNothing; set { if (value) Mode = ExecutionMode.DoNothing; } }

  /// <summary>Choice "dwell".</summary>
  public bool IsWait { get => _mode == ExecutionMode.Wait; set { if (value) Mode = ExecutionMode.Wait; } }

  /// <summary>Choice "call a program of the machine".</summary>
  public bool IsCallProgram { get => _mode == ExecutionMode.CallProgram; set { if (value) Mode = ExecutionMode.CallProgram; } }

  /// <summary>Choice "interpreter method".</summary>
  public bool IsCallMethod { get => _mode == ExecutionMode.CallMethod; set { if (value) Mode = ExecutionMode.CallMethod; } }

  /// <summary>Choice "as another command".</summary>
  public bool IsAlias { get => _mode == ExecutionMode.Alias; set { if (value) Mode = ExecutionMode.Alias; } }

  /// <summary>The command of the interpreter this one is executed as, as typed (<c>G73</c>).</summary>
  public string AliasOf
  {
    get => _aliasOf;
    set
    {
      if (!Set(ref _aliasOf, value))
        return;

      OnPropertyChanged(nameof(AliasNote));
      Changed();
    }
  }

  /// <summary>The command of the interpreter this one is executed as, or <c>null</c> when it is not one.</summary>
  private CatalogCommand? AliasTarget =>
    _aliasOf.Trim().Length > 0 ? _context.Commands.GetValueOrDefault(CommandCode.Normalize(_aliasOf)) : null;

  /// <summary>What the command does as the other one, for the card.</summary>
  public string AliasNote => !IsAlias || AliasTarget is not { } target ? "" :
    $"{Code} выполняется обработчиком {target.Code} ({target.Handler}) со всей его логикой" +
    (target.Parameters.Count > 0 ? $"; аргументы {target.Code}: {string.Join(" ", target.Parameters.Select(p => p.Address))} читаются и в кадре с {Code}." : ".") +
    (target.Register is "INTERP" ? " Внимание: интерполяцию интерпретатор проверяет по своему регистру в кадре — как G0–G3 команда может работать не полностью." : "");

  /// <summary>Choice "own logic".</summary>
  public bool IsLogic { get => _mode == ExecutionMode.Logic; set { if (value) Mode = ExecutionMode.Logic; } }

  /// <summary>File of the logic, relative to the folder of the configuration.</summary>
  public string LogicFile
  {
    get => _logicFile;
    set
    {
      if (!Set(ref _logicFile, value))
        return;

      OnPropertyChanged(nameof(LogicStatus));
      Changed();
    }
  }

  /// <summary>Full path of the logic file, or <c>null</c> when no interpreter is open or the path is not valid.</summary>
  public string? LogicPath =>
    _context.ConfigurationFolder is { } folder && CommandSetting.IsValidLogicFile(_logicFile.Trim())
      ? Path.Combine(folder, _logicFile.Trim().Replace('/', '\\'))
      : null;

  /// <summary>Whether the logic file exists.</summary>
  public bool LogicExists => LogicPath is { } path && File.Exists(path);

  /// <summary>What the check of the logic file found, for the card.</summary>
  public string LogicStatus => !IsLogic ? "" : LogicProblem() ?? "Логика прочитана, ошибок нет.";

  /// <summary>Reads the logic file again after it was edited.</summary>
  public void RefreshLogic()
  {
    if (!IsLogic)
      return;

    _logicCheck = null;
    // the file changed, not the setting: nothing to save
    OnPropertyChanged(nameof(LogicStatus));
    OnPropertyChanged(nameof(StateBrush));
    OnPropertyChanged(nameof(StateText));
    OnPropertyChanged(nameof(Problem));
    UpdateUsage();
  }

  /// <summary>
  /// Text of a new logic file: the rules, then a start made of the time arguments of the command.
  /// </summary>
  public string NewLogicText()
  {
    var text = new System.Text.StringBuilder();
    text.Append($"! Логика {Code}{(Description.Length > 0 ? $" ({Description})" : "")}\r\n");
    text.Append(CommandLogic.Help);
    string arguments = string.Join(", ", Arguments.Select(a => $"{a.Address} — {ArgumentItem.UnitChoices.First(u => u.Unit == a.Unit).Title}"));
    text.Append($"! Аргументы: {(arguments.Length > 0 ? arguments : "нет")}.\r\n\r\n");
    text.Append($"program {Code}\r\n");
    var times = Arguments.Where(a => a.Unit != ArgumentUnit.Number).ToList();
    for (int i = 0; i < times.Count; i++)
    {
      text.Append($"  {(i == 0 ? "if" : "else if")} Defined({times[i].Address}) then\r\n");
      text.Append($"    Delay {times[i].Address}{(times[i].Unit == ArgumentUnit.Seconds ? "                 ! секунды" : "                 ! миллисекунды")}\r\n");
    }

    if (times.Count > 0)
      text.Append("  else\r\n    Warning \"в кадре нет времени паузы\"\r\n");
    else
      text.Append("  ! например: if Defined(X) then Call CoolantOn\r\n");
    text.Append("end\r\n");
    return text.ToString();
  }

  /// <summary>Why the logic cannot be executed, or <c>null</c>; the file is read again only when it changes.</summary>
  private string? LogicProblem()
  {
    if (LogicPath is not { } path)
      return CommandSetting.IsValidLogicFile(_logicFile.Trim())
        ? null
        : $"{Code}: файл логики — путь внутри папки интерпретатора, например {CommandSetting.DefaultLogicFile(Code)}.";

    DateTime written = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
    if (_logicCheck is not { } check || check.Path != path || check.Written != written)
    {
      var (read, error) = ReadLogic(path, written == DateTime.MinValue);
      _logicCheck = check = (path, written, read, error);
    }

    if (check.Logic is not { } logic)
      return check.Error;

    // the arguments may change after the file was read
    return logic.Check(Arguments.Select(a => a.ToArgument()).ToList(), _context.Methods) is { } problem
      ? $"{Code}, логика: {problem}"
      : null;
  }

  /// <summary>The actions of the interpreter the logic can call (<c>Call CoolantOn</c>).</summary>
  public IReadOnlyCollection<string> LogicMethods => _context.Methods;

  /// <summary>
  /// Checks a text of the logic as it is being typed, with the arguments of the command: <c>null</c> when it has no
  /// error, otherwise the error and its line (0 when the error has no line).
  /// </summary>
  public (int Line, string Message)? CheckLogicText(string text)
  {
    string? problem;
    try
    {
      problem = CommandLogic.Parse(text).Check(Arguments.Select(a => a.ToArgument()).ToList(), _context.Methods);
    }
    catch (FormatException ex)
    {
      problem = ex.Message;
    }

    if (problem == null)
      return null;
    var match = System.Text.RegularExpressions.Regex.Match(problem, @"^Строка (\d+)");
    return (match.Success ? int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0, problem);
  }

  private (CommandLogic? Logic, string? Error) ReadLogic(string path, bool absent)
  {
    if (absent)
      return (null, $"{Code}: файла логики нет — нажмите «Открыть», он будет создан.");

    try
    {
      return (CommandLogic.Parse(File.ReadAllText(path)), null);
    }
    catch (FormatException ex)
    {
      return (null, $"{Code}, логика: {ex.Message}");
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      return (null, $"{Code}: файл логики не читается: {ex.Message}");
    }
  }

  private string _unusedNote = "";

  /// <summary>
  /// Which arguments the interpreter reads with the command but the chosen execution does not use, and what to do;
  /// empty when every argument is used.
  /// </summary>
  public string UnusedNote { get => _unusedNote; private set => Set(ref _unusedNote, value); }

  /// <summary>
  /// Marks the arguments nobody uses: an argument of the reference or added by the user is read only when the
  /// setting is stored, and its value is used only by a dwell from the arguments (a time) or by the logic that names
  /// it. The arguments of the interpreter are its handler's.
  /// </summary>
  private void UpdateUsage()
  {
    bool read = ToSetting().Arguments.Count > 0;
    IReadOnlyCollection<string>? inLogic = null;
    if (_mode == ExecutionMode.Logic)
    {
      LogicProblem();
      inLogic = _logicCheck?.Logic?.Addresses;
    }

    var unused = new List<ArgumentItem>();
    foreach (ArgumentItem argument in Arguments)
    {
      // a call gives every word of the block to the program as an argument (X is #24 …), but G L N O P;
      // with variables set, only the addresses that have one (a cycle moves to the point by the axes of the plane)
      bool isUnused = _mode == ExecutionMode.CallProgram
        ? IsExplicitCall ? argument.Variable == null && !argument.Required && !(_callAsCycle && (argument.Modal || argument.Address is "X" or "Y" or "Z"))
                         : NotAnArgumentOfACall(argument.Address)
        : read && argument.Source != ArgumentSource.Interpreter && _mode switch
      {
        ExecutionMode.DoNothing => false, // ignored on purpose
        ExecutionMode.Wait when _waitFromArguments => argument.Unit == ArgumentUnit.Number,
        ExecutionMode.Logic => inLogic != null && !inLogic.Contains(argument.Address),
        ExecutionMode.Alias => AliasTarget is { } target && target.Parameters.All(p => p.Address != argument.Address),
        _ => true,
      };
      argument.IsUnused = isUnused;
      if (isUnused)
        unused.Add(argument);
    }

    if (unused.Count == 0)
    {
      UnusedNote = "";
      return;
    }

    string names = string.Join(", ", unused.Select(a => a.Address));
    string verb = unused.Count == 1 ? "читается с командой, но не используется" : "читаются с командой, но не используются";
    UnusedNote = _mode switch
    {
      ExecutionMode.Standard => $"{names} {verb}: обработчик интерпретатора ({HandlerText}) их не знает. " +
                                "Чтобы взять время из аргумента — «Пауза → из аргументов команды», для своего правила — «Своя логика».",
      ExecutionMode.Wait when _waitFromArguments => $"{names} {verb}: пауза берёт только аргументы-время — задайте единицу (секунды или миллисекунды).",
      ExecutionMode.Logic => $"{names} {verb}: файл логики их не читает.",
      ExecutionMode.Alias => $"{names} {verb}: у {AliasTarget?.Code} таких аргументов нет.",
      ExecutionMode.CallProgram when IsExplicitCall => $"{names} {verb}: у них нет переменной — в программу не передаются.",
      ExecutionMode.CallProgram => $"{names} {verb}: буквы G, L, N, O, P в программу не передаются (L — число повторов вызова). Чтобы передать P — задайте ему переменную, например #16.",
      _ => $"{names} {verb} выбранным выполнением.",
    };
  }

  private static bool NotAnArgumentOfACall(string address) => address is "G" or "L" or "N" or "O" or "P";

  /// <summary>Some argument has a variable: only such values go to the program, each to its variable.</summary>
  private bool IsExplicitCall => Arguments.Any(a => a.Variable != null);

  /// <summary>Choice of the call: once, in the block of the command.</summary>
  public bool IsCallOnce { get => !_callAsCycle; set { if (value) IsCallCycle = false; } }

  /// <summary>Choice of the call: as a cycle, at every point to G80.</summary>
  public bool IsCallCycle
  {
    get => _callAsCycle;
    set
    {
      if (!Set(ref _callAsCycle, value))
        return;
      OnPropertyChanged(nameof(IsCallOnce));
      OnPropertyChanged(nameof(ProgramStatus));
      Changed();
    }
  }

  /// <summary>Where the program to call is: its file in the folder of the machine's programs, or that it is not there.</summary>
  public string ProgramStatus
  {
    get
    {
      if (!IsCallProgram || _program.Trim().Length == 0)
        return IsCallProgram ? "Выберите программу из папки Programs или впишите её номер." : "";
      string name = InterpreterConfig.Fanuc.Macro.MacroProgram.NormalizeName(_program);
      if (_context.Programs.Find(name) is not { } program)
        return $"{name} нет в папке Programs: она будет искаться в самой УП, а если нет и там — тревога при расчёте.";
      string file = _context.ConfigurationFolder is { } root ? Path.GetRelativePath(Path.Combine(root, "Programs"), program.Source) : program.Source;
      string arguments = "Значения адресов идут в переменные из таблицы ниже.";
      string cycle = _callAsCycle
        ? " Как цикл: в кадре с командой и в каждом следующем кадре с точкой — быстрый подвод в точку, затем вызов программы; до G80 или G00…G03."
        : "";
      return $"{name}{(program.Title.Length > 0 ? " (" + program.Title + ")" : "")} — файл {file}. {arguments}{cycle}";
    }
  }

  /// <summary>The folder of the machine's programs was read again.</summary>
  public void RefreshProgram() => OnPropertyChanged(nameof(ProgramStatus));

  /// <summary>Choice of the dwell: the time is taken from the arguments of the block.</summary>
  public bool IsWaitFromArguments
  {
    get => _waitFromArguments;
    set
    {
      if (!Set(ref _waitFromArguments, value))
        return;

      OnPropertyChanged(nameof(IsWaitFixedTime));
      OnPropertyChanged(nameof(IsWaitFixed));
      Changed();
    }
  }

  /// <summary>Choice of the dwell: a fixed time.</summary>
  public bool IsWaitFixedTime { get => !_waitFromArguments; set { if (value) IsWaitFromArguments = false; } }

  /// <summary>Whether the fixed time can be typed.</summary>
  public bool IsWaitFixed => _mode == ExecutionMode.Wait && !_waitFromArguments;

  /// <summary>Dwell time as typed, in seconds.</summary>
  public string WaitSeconds { get => _waitSeconds; set { if (Set(ref _waitSeconds, value)) Changed(); } }

  /// <summary>The program to call, as typed: <c>O9010</c>.</summary>
  public string Program
  {
    get => _program;
    set
    {
      if (!Set(ref _program, value))
        return;
      OnPropertyChanged(nameof(ProgramStatus));
      Changed();
    }
  }

  /// <summary>Method name.</summary>
  public string Method { get => _method; set { if (Set(ref _method, value)) Changed(); } }

  /// <summary>The first problem of the setting, or <c>null</c>.</summary>
  public string? Problem => _mode switch
  {
    ExecutionMode.Standard when IsCustom => $"{Code}: выберите выполнение своей команды или удалите её.",
    ExecutionMode.Wait when _waitFromArguments && !Arguments.Any(a => a.Unit != ArgumentUnit.Number) =>
      $"{Code}: пауза берёт время из аргументов, но ни у одного аргумента не задана единица времени (секунды или миллисекунды).",
    ExecutionMode.Wait when !_waitFromArguments && (!TryParseSeconds(out double s) || !(s > 0)) => $"{Code}: время паузы — число больше нуля, например 0.5.",
    ExecutionMode.CallProgram when string.IsNullOrWhiteSpace(_program) => $"{Code}: не выбрана программа для вызова.",
    ExecutionMode.CallProgram when Arguments.FirstOrDefault(a => a.IsVariableInvalid) is { } bad =>
      $"{Code}: переменная аргумента {bad.Address} — номер локальной переменной #1…#33, например #18.",
    ExecutionMode.CallMethod when string.IsNullOrWhiteSpace(_method) => $"{Code}: не выбран метод.",
    ExecutionMode.Logic when LogicProblem() is { } problem => problem,
    ExecutionMode.Alias when _aliasOf.Trim().Length == 0 => $"{Code}: выберите команду, которой выполнять {Code}.",
    ExecutionMode.Alias when CommandCode.Normalize(_aliasOf) == Code => $"{Code}: команда не может выполняться сама собой.",
    ExecutionMode.Alias when AliasTarget == null => $"{Code}: интерпретатор не читает {CommandCode.Normalize(_aliasOf)} — выберите команду из списка.",
    ExecutionMode.Alias when AliasTarget is { Handler.Length: 0 } t => $"{Code}: у {t.Code} нет обработчика в интерпретаторе — выполнять нечем.",
    _ => ToSetting().Validate(),
  };

  /// <summary>Makes the setting to store.</summary>
  public CommandSetting ToSetting() => new()
  {
    Code = Code,
    Mode = _mode,
    WaitSeconds = !_waitFromArguments && TryParseSeconds(out double seconds) ? seconds : 0,
    WaitFromArguments = _mode == ExecutionMode.Wait && _waitFromArguments,
    // configured or changed: the whole list is stored, so that the interpreter reads the arguments of the table too;
    // the logic always has its list: the interpreter notes the values of the arguments it names
    // a call stores its list when an argument has a setting of the call (a variable, required, remembered)
    Arguments = _mode == ExecutionMode.Logic || (_mode != ExecutionMode.Standard || ArgumentsChanged) && ArgumentsDifferFromInterpreter
                || (_mode == ExecutionMode.CallProgram && Arguments.Any(a => a.IsCallChanged))
      ? Arguments.Select(a => a.ToArgument(_mode == ExecutionMode.CallProgram, _callAsCycle)).ToList()
      : [],
    CallAsCycle = _mode == ExecutionMode.CallProgram && _callAsCycle,
    Program = _mode == ExecutionMode.CallProgram && _program.Trim().Length > 0 ? InterpreterConfig.Fanuc.Macro.MacroProgram.NormalizeName(_program) : "",
    Method = _method.Trim(),
    LogicFile = _mode == ExecutionMode.Logic ? _logicFile.Trim() : "",
    AliasOf = _mode == ExecutionMode.Alias ? CommandCode.Normalize(_aliasOf) : "",
    Description = IsCustom ? _customDescription.Trim() : "",
  };

  /// <summary>Whether the item matches the search text (code or description).</summary>
  public bool Matches(string search) =>
    search.Length == 0
    || Code.Contains(search, StringComparison.OrdinalIgnoreCase)
    || Description.Contains(search, StringComparison.OrdinalIgnoreCase)
    || (Command?.Comment.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);

  private bool TryParseSeconds(out double seconds) =>
    double.TryParse(_waitSeconds.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds);

  private void Changed()
  {
    OnPropertyChanged(nameof(State));
    OnPropertyChanged(nameof(StateBrush));
    OnPropertyChanged(nameof(StateText));
    OnPropertyChanged(nameof(Problem));
    OnPropertyChanged(nameof(LogicStatus));
    OnPropertyChanged(nameof(RegisterText));
    OnPropertyChanged(nameof(ProgramStatus));
    UpdateUsage();
    _changed();
  }

  private static Brush Frozen(Color color)
  {
    var brush = new SolidColorBrush(color);
    brush.Freeze();
    return brush;
  }
}
