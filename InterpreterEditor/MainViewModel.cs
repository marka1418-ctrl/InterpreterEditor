using System.Collections.ObjectModel;
using System.IO;
using System.Xml.Linq;
using InterpreterConfig;
using InterpreterConfig.Fanuc.Macro;

namespace InterpreterEditor;

/// <summary>Which commands the list shows.</summary>
public enum SourceFilter
{
  /// <summary>Every command.</summary>
  All,
  /// <summary>Commands of the base interpreter.</summary>
  Interpreter,
  /// <summary>Commands whose execution was changed.</summary>
  Changed,
  /// <summary>Codes of the reference that the interpreter does not read.</summary>
  NotInInterpreter,
}

/// <summary>A command of the interpreter another command can be executed as.</summary>
public sealed record AliasTarget(string Code, string Description);

/// <summary>A choice of the source filter.</summary>
public sealed record SourceFilterChoice(SourceFilter Value, string Title);

/// <summary>A node of the command tree: a kind or a group of the reference, with commands or other nodes.</summary>
public sealed class TreeNode(string title, IEnumerable<object> children)
{
  /// <summary>Title with the number of commands.</summary>
  public string Title { get; } = title;

  /// <summary>Nodes or commands.</summary>
  public IReadOnlyList<object> Children { get; } = children.ToList();
}

/// <summary>The view model of the main window.</summary>
public sealed class MainViewModel : ObservableObject
{
  private readonly EditorSettings _settings = EditorSettings.Load();
  private List<CommandItem> _items = [];
  private string? _snciPath;
  private string? _configurationPath;
  private string? _builtSnci;
  private CommandItem? _selected;
  private SourceFilterChoice _filter;
  private string _search = "";
  private bool _dirty;
  private string _status = "Откройте файл .snci интерпретатора (Файл → Открыть).";
  private IReadOnlyList<CommandParameter> _methods = [];
  private readonly EditorContext _context = new();
  private readonly List<FileSystemWatcher> _watchers = [];

  /// <summary>Creates the view model and opens the last interpreter.</summary>
  public MainViewModel()
  {
    Filters =
    [
      new(SourceFilter.All, "Все"),
      new(SourceFilter.Interpreter, "Есть в интерпретаторе"),
      new(SourceFilter.Changed, "Изменённые"),
      new(SourceFilter.NotInInterpreter, "Нет в интерпретаторе"),
    ];
    _filter = Filters[0];
  }

  /// <summary>Opens the interpreter of the previous session, if it still exists.</summary>
  public void OpenLast()
  {
    if (_settings.LastSnci is { } last && File.Exists(last))
      Open(last);
  }

  /// <summary>Choices of the source filter.</summary>
  public IReadOnlyList<SourceFilterChoice> Filters { get; }

  /// <summary>The command tree.</summary>
  public ObservableCollection<TreeNode> Tree { get; } = [];

  /// <summary>Whether an interpreter is open and can be read again.</summary>
  public bool IsOpen => _snciPath != null;

  /// <summary>Reads the interpreter and the configuration again; unsaved changes are lost.</summary>
  public void Reload() => Open(_snciPath!);

  /// <summary>
  /// Adds a command of the user and selects it. Returns why it cannot be added, or <c>null</c>.
  /// A code the list already has is selected instead.
  /// </summary>
  public string? AddCustom(string code, string description)
  {
    string normalized = CommandCode.Normalize(code);
    var (address, value) = CommandCode.Split(normalized);
    bool gm = address is "G" or "M" && value is >= 0;
    if (!gm && !CommandCode.IsWord(normalized))
      return CommandCode.IsReservedWord(normalized)
        ? $"{normalized} — слово языка макропрограмм, командой быть не может."
        : "Код — буква G или M и номер (M100, G28.1) или слово из латинских букв (WZW).";

    if (_items.FirstOrDefault(i => i.Code == normalized) is { } existing)
    {
      ShowItem(existing);
      return existing.Command != null
        ? $"{normalized} уже есть в интерпретаторе — выберите для неё выполнение."
        : $"{normalized} уже есть в списке — выберите для неё выполнение.";
    }

    var setting = new CommandSetting { Code = normalized, Mode = ExecutionMode.DoNothing, Description = description.Trim() };
    var item = new CommandItem(normalized, null, setting, _context, OnItemChanged);
    _items.Add(item);
    _items.Sort((left, right) => CommandCode.Compare(left.Code, right.Code));
    SetDirty(true);
    ShowItem(item);
    Status = $"Добавлена команда {normalized}. Сохраните настройку, чтобы интерпретатор её читал.";
    return null;
  }

  /// <summary>Removes a command of the user.</summary>
  public void RemoveCustom(CommandItem item)
  {
    if (!item.IsCustom || !_items.Remove(item))
      return;

    SetDirty(true);
    Selected = null;
    BuildTree();
    Status = $"Команда {item.Code} удалена.";
  }

  /// <summary>Shows a command in the list and selects it.</summary>
  private void ShowItem(CommandItem item)
  {
    _search = "";
    OnPropertyChanged(nameof(Search));
    _filter = Filters[0];
    OnPropertyChanged(nameof(Filter));
    BuildTree();
    Selected = item;
  }

  /// <summary>The commands of the interpreter a command can be executed as.</summary>
  public IReadOnlyList<AliasTarget> AliasTargets { get; private set; } = [];

  /// <summary>Methods for the "call method" choice.</summary>
  public IReadOnlyList<CommandParameter> Methods { get => _methods; private set => Set(ref _methods, value); }

  /// <summary>Note under the method list.</summary>
  public string MethodsNote => _methods.Count == 0
    ? "Интерпретатор не объявил действий (нет списка CallableMethods)."
    : "";

  /// <summary>The selected command.</summary>
  public CommandItem? Selected { get => _selected; set { if (Set(ref _selected, value)) OnPropertyChanged(nameof(HasSelection)); } }

  /// <summary>Whether a command is selected.</summary>
  public bool HasSelection => _selected != null;

  /// <summary>The selected source filter.</summary>
  public SourceFilterChoice Filter { get => _filter; set { if (Set(ref _filter, value)) BuildTree(); } }

  /// <summary>Search text.</summary>
  public string Search { get => _search; set { if (Set(ref _search, value)) BuildTree(); } }

  /// <summary>Text of the status bar.</summary>
  public string Status { get => _status; private set => Set(ref _status, value); }

  /// <summary>Warnings of the last reading, one per line.</summary>
  public string Warnings { get; private set; } = "";

  /// <summary>Window title.</summary>
  public string Title => _snciPath == null
    ? "Редактор интерпретатора"
    : $"Редактор интерпретатора — {_snciPath}{(_dirty ? " *" : "")}";

  /// <summary>Whether there are unsaved changes.</summary>
  public bool IsDirty => _dirty;

  /// <summary>Path of the configuration file.</summary>
  public string ConfigurationPath => _configurationPath ?? "";

  /// <summary>Folder of the opened <c>.snci</c> file, to start the subprogram file dialog in.</summary>
  public string? SnciFolder => _snciPath == null ? null : Path.GetDirectoryName(_snciPath);

  /// <summary>
  /// Opens an interpreter: its commands are read from the build next to the <c>.snci</c> file or in its <c>bin</c>
  /// folder; the configuration is the <c>&lt;name&gt;.commands.xml</c> next to the selected <c>.snci</c>.
  /// </summary>
  public void Open(string snciPath)
  {
    snciPath = Path.GetFullPath(snciPath);
    var warnings = new List<string>();
    string builtSnci = FindBuiltSnci(snciPath)
      ?? throw new FileNotFoundException(
        $"Рядом с {Path.GetFileName(snciPath)} и в папке bin нет собранной DLL интерпретатора. Соберите интерпретатор (dotnet build) и откройте снова.");

    InterpreterCatalog catalog = InterpreterCatalogLoader.Load(builtSnci);
    warnings.AddRange(catalog.Warnings);

    string configurationPath = CommandConfiguration.FileNameFor(snciPath);
    CommandConfiguration configuration = File.Exists(configurationPath) ? CommandConfiguration.Load(configurationPath) : new();

    _context.ConfigurationFolder = Path.GetDirectoryName(configurationPath);
    _context.Methods = catalog.Methods.Select(m => m.Address).ToList();
    _references = ControlReference.LoadFolder(ReferencesFolder, warnings);
    _cncSystem = CncSystemOf(snciPath);
    _context.Reference = ChooseReference(snciPath);
    _context.Parsed = catalog.ParsedCommands
      .GroupBy(p => p.Address, StringComparer.Ordinal)
      .ToDictionary(g => g.Key, g => g.First().Description, StringComparer.Ordinal);
    var byCode = catalog.Commands.ToDictionary(c => c.Code, StringComparer.Ordinal);
    _context.Commands = byCode;
    AliasTargets = catalog.Commands
      .Where(c => c.Kind is CommandKind.G or CommandKind.M && c.Handler.Length > 0)
      .OrderBy(c => c.Code, Comparer<string>.Create(CommandCode.Compare))
      .Select(c => new AliasTarget(c.Code, _context.Reference.Find(c.Code)?.Description ?? c.Comment))
      .ToList();
    OnPropertyChanged(nameof(AliasTargets));
    var codes = byCode.Keys
      .Concat(_context.Reference.All.Select(c => c.Code))
      .Concat(_context.Parsed.Keys)
      .Concat(configuration.Settings.Select(s => s.Code))
      .Distinct(StringComparer.Ordinal);
    _items = codes
      .Select(code => new CommandItem(code, byCode.GetValueOrDefault(code), configuration.Find(code), _context, OnItemChanged))
      .OrderBy(i => i.Code, Comparer<string>.Create(CommandCode.Compare))
      .ToList();

    _snciPath = snciPath;
    OnPropertyChanged(nameof(ReferenceTitle));
    OnPropertyChanged(nameof(Reference));
    _builtSnci = builtSnci;
    _configurationPath = configurationPath;
    _preprocessFile = configuration.PreprocessFile;
    OnPropertyChanged(nameof(IsOpen));
    OnPropertyChanged(nameof(IsPreprocessOn));
    LoadPrograms();
    WatchLogic();
    _settings.LastSnci = snciPath;
    _settings.Save();
    Methods = catalog.Methods;
    OnPropertyChanged(nameof(MethodsNote));
    SetDirty(false);
    Warnings = string.Join(Environment.NewLine, warnings);
    OnPropertyChanged(nameof(Warnings));
    OnPropertyChanged(nameof(ConfigurationPath));
    BuildTree();
    Selected = null;

    int inInterpreter = _items.Count(i => i.Command != null || i.IsParsed);
    string reference = _context.Reference.IsEmpty
      ? "справочник стойки не выбран"
      : $"кодов справочника {_context.Reference.Control}, которых он не читает: {_items.Count(i => i.State == CommandState.NotInInterpreter && !i.IsCustom)}";
    Status = $"Интерпретатор: {inInterpreter} команд; {reference}; " +
             $"изменено: {configuration.Settings.Count()}; программ станка: {_context.Programs.Programs.Count}; " +
             $"сборка: {builtSnci}{(warnings.Count > 0 ? $"; предупреждений: {warnings.Count} (Вид → Предупреждения)" : "")}";
  }

  /// <summary>The folder of the reference files next to the editor.</summary>
  public static string ReferencesFolder => Path.Combine(AppContext.BaseDirectory, ControlReference.FolderName);

  private List<ControlReference> _references = [];
  private string? _cncSystem;

  /// <summary>The references of the folder <c>References</c>, for the menu.</summary>
  public IReadOnlyList<ControlReference> References => _references;

  /// <summary>The reference shown now.</summary>
  public ControlReference Reference => _context.Reference;

  /// <summary>Whether the reference is chosen by <c>CNCSystem</c> of the <c>.snci</c> file, not by the user.</summary>
  public bool IsReferenceAutomatic => _snciPath == null || !_settings.References.ContainsKey(_snciPath);

  /// <summary>What the menu and the status say about the reference.</summary>
  public string ReferenceTitle => _context.Reference.IsEmpty
    ? "Справочник стойки: нет"
    : $"Справочник стойки: {_context.Reference.Control}{(IsReferenceAutomatic ? " (по CNCSystem)" : "")}";

  /// <summary>
  /// The reference of an interpreter: the one the user chose for it, otherwise the one whose control is named in
  /// <c>CNCSystem</c> of its <c>.snci</c> file, otherwise none.
  /// </summary>
  private ControlReference ChooseReference(string snciPath)
  {
    if (_settings.References.TryGetValue(snciPath, out string? chosen))
    {
      if (chosen.Length == 0)
        return ControlReference.Empty;
      if (_references.FirstOrDefault(r => string.Equals(r.Control, chosen, StringComparison.OrdinalIgnoreCase)) is { } reference)
        return reference;
    }

    return ControlReference.ForSystem(_references, _cncSystem) ?? ControlReference.Empty;
  }

  /// <summary>
  /// Chooses the reference of the opened interpreter: a control name, <c>""</c> for none, <c>null</c> for the choice by
  /// <c>CNCSystem</c>. Returns why it cannot be changed now, or <c>null</c>.
  /// </summary>
  public string? SetReference(string? control)
  {
    if (_snciPath == null)
      return "Сначала откройте интерпретатор.";
    if (_dirty)
      return "Сохраните настройку или отмените изменения: при смене справочника список команд строится заново.";

    if (control == null)
      _settings.References.Remove(_snciPath);
    else
      _settings.References[_snciPath] = control;
    _settings.Save();
    Open(_snciPath);
    return null;
  }

  /// <summary>Reads <c>CNCSystem</c> of a <c>.snci</c> file; <c>null</c> when it has none.</summary>
  private static string? CncSystemOf(string snciPath)
  {
    try
    {
      return XDocument.Load(snciPath).Root?.Element("CNCSystem")?.Value;
    }
    catch (Exception ex) when (ex is System.Xml.XmlException or IOException)
    {
      return null;
    }
  }

  /// <summary>Saves the configuration. Returns <c>false</c> and says why when a setting is incomplete.</summary>
  public bool Save()
  {
    if (_configurationPath == null)
      return false;

    if (_items.Select(i => i.Problem).FirstOrDefault(p => p != null) is { } problem)
    {
      Status = "Не сохранено: " + problem;
      return false;
    }

    var configuration = new CommandConfiguration { PreprocessFile = _preprocessFile };
    foreach (CommandItem item in _items)
      configuration.Set(item.ToSetting());

    configuration.Save(_configurationPath);
    // the interpreter reads the file next to its DLL: refresh the copy of the build, so that the CAM system sees the
    // change without a rebuild (the build copies the file there too)
    string builtPath = _builtSnci == null ? _configurationPath : CommandConfiguration.FileNameFor(_builtSnci);
    if (!string.Equals(builtPath, _configurationPath, StringComparison.OrdinalIgnoreCase))
    {
      configuration.Save(builtPath);
      foreach (CommandSetting setting in configuration.Settings.Where(s => s.Mode == ExecutionMode.Logic))
        CopyToBuild(CommandConfiguration.LogicPath(_configurationPath, setting));
      if (configuration.PreprocessPath(_configurationPath) is { } preprocess)
        CopyToBuild(preprocess);
      if (Directory.Exists(ProgramsFolder))
        foreach (string file in Directory.EnumerateFiles(ProgramsFolder, "*", SearchOption.AllDirectories))
          CopyToBuild(file);
    }

    SetDirty(false);
    Status = $"Сохранено: {_configurationPath}" +
             (builtPath != _configurationPath ? $" и копия в сборке {builtPath}" : "") +
             $" (изменено команд: {configuration.Settings.Count()}).";
    return true;
  }

  /// <summary>
  /// The logic file of a command, created with a start when it does not exist yet. Returns <c>null</c> and says why
  /// when the path is not valid.
  /// </summary>
  public string? PrepareLogicFile(CommandItem item)
  {
    if (item.LogicPath is not { } path)
    {
      Status = item.LogicStatus;
      return null;
    }

    if (!File.Exists(path))
    {
      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      File.WriteAllText(path, item.NewLogicText(), new System.Text.UTF8Encoding(false));
      Status = $"Создан файл логики {path}.";
      WatchLogic();
    }

    item.RefreshLogic();
    return path;
  }

  /// <summary>The file of the preprocessing of blocks, relative to the configuration; empty when it is off.</summary>
  private string _preprocessFile = "";

  /// <summary>Whether the preprocessing of blocks is on.</summary>
  public bool IsPreprocessOn => _preprocessFile.Length > 0;

  /// <summary>
  /// The file of the preprocessing of blocks, created with the help when it does not exist; turns the preprocessing on
  /// (the configuration has to be saved). <c>null</c> when no interpreter is open.
  /// </summary>
  public string? PreparePreprocessFile()
  {
    if (_configurationPath == null)
      return null;

    bool turnedOn = _preprocessFile.Length == 0;
    if (turnedOn)
      _preprocessFile = CommandConfiguration.DefaultPreprocessFile;
    string path = new CommandConfiguration { PreprocessFile = _preprocessFile }.PreprocessPath(_configurationPath)!;
    if (!File.Exists(path))
    {
      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      File.WriteAllText(path, CommandLogic.PreprocessHelp + "\r\n", new System.Text.UTF8Encoding(false));
    }

    if (turnedOn)
    {
      SetDirty(true);
      OnPropertyChanged(nameof(IsPreprocessOn));
      Status = $"Предобработка кадров включена: {path}. Сохраните настройку (Ctrl+S), чтобы интерпретатор её выполнял.";
    }
    return path;
  }

  /// <summary>Turns the preprocessing of blocks off; its file stays.</summary>
  public void TurnPreprocessOff()
  {
    if (_preprocessFile.Length == 0)
      return;
    _preprocessFile = "";
    SetDirty(true);
    OnPropertyChanged(nameof(IsPreprocessOn));
    Status = "Предобработка кадров выключена (файл остался). Сохраните настройку (Ctrl+S).";
  }

  /// <summary>The program the logic files are opened in; <c>null</c> for the editor built into this one.</summary>
  public string? LogicEditor => _settings.LogicEditor is { } path && File.Exists(path) ? path : null;

  /// <summary>Name of the program the logic files are opened in, for the button.</summary>
  public string LogicEditorName => LogicEditor is { } path ? TextEditors.NameOf(path) : "редакторе";

  /// <summary>Chooses the program the logic files are opened in; <c>null</c> for the built-in editor.</summary>
  public void SetLogicEditor(string? path)
  {
    _settings.LogicEditor = path;
    _settings.Save();
    OnPropertyChanged(nameof(LogicEditor));
    OnPropertyChanged(nameof(LogicEditorName));
    Status = path == null ? "Файлы логики и программы открываются во встроенном редакторе." : $"Файлы логики и программы открываются в программе: {LogicEditorName}.";
  }

  /// <summary>Reads the logic files and the programs of the machine again: the user edited them, or put new ones.</summary>
  public void RefreshLogic()
  {
    foreach (CommandItem item in _items.Where(i => i.IsLogic))
      item.RefreshLogic();
    if (IsOpen)
      LoadPrograms();
  }

  /// <summary>The folder of the machine's programs, next to the configuration: <c>…\Programs</c>.</summary>
  public string ProgramsFolder => _context.ConfigurationFolder is { } root ? Path.Combine(root, MacroLibrary.FolderName) : "";

  /// <summary>The programs of the machine for the choice of the program to call.</summary>
  public IReadOnlyList<ProgramChoice> MachinePrograms { get; private set; } = [];

  /// <summary>How many programs the folder has and what is wrong with it.</summary>
  public string ProgramsNote { get; private set; } = "";

  /// <summary>Reads the folder of the machine's programs.</summary>
  private void LoadPrograms()
  {
    MacroLibrary library = ProgramsFolder.Length > 0 ? MacroLibrary.Load(ProgramsFolder) : MacroLibrary.Empty;
    _context.Programs = library;
    var programs = library.Programs.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
      .Select(p => new ProgramChoice(p.Name, p.Title)).ToList();
    string note = (library.Programs.Count == 0
                    ? $"В папке {ProgramsFolder} программ нет. Выгрузите их со станка и положите туда как есть."
                    : $"Программы станка: {library.Programs.Count} в папке {ProgramsFolder}.")
                  + string.Concat(library.Problems.Select(p => Environment.NewLine + p));
    // the list is replaced only when it changed: a new list makes the box of the program forget the chosen one
    if (!programs.Select(p => (p.Name, p.Title)).SequenceEqual(MachinePrograms.Select(p => (p.Name, p.Title))))
    {
      MachinePrograms = programs;
      OnPropertyChanged(nameof(MachinePrograms));
    }
    if (note != ProgramsNote)
    {
      ProgramsNote = note;
      OnPropertyChanged(nameof(ProgramsNote));
    }
    foreach (CommandItem item in _items.Where(i => i.IsCallProgram))
      item.RefreshProgram();
  }

  /// <summary>Opens the folder of the machine's programs in Explorer, creating it when there is none.</summary>
  public void OpenProgramsFolder()
  {
    if (ProgramsFolder.Length == 0)
      return;
    Directory.CreateDirectory(ProgramsFolder);
    WatchLogic();
    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{ProgramsFolder}\"") { UseShellExecute = true });
  }

  /// <summary>
  /// The file of the program a command calls, created with a start (<c>O9010</c> … <c>M99</c>) when the folder does
  /// not have it. Returns <c>null</c> and says why when no program is chosen.
  /// </summary>
  public string? PrepareProgramFile(CommandItem item)
  {
    if (item.Program.Trim().Length == 0 || ProgramsFolder.Length == 0)
    {
      Status = "Выберите программу или впишите её номер, например O9010.";
      return null;
    }
    string name = MacroProgram.NormalizeName(item.Program);
    if (_context.Programs.Find(name) is { } program)
      return program.Source;

    string path = Path.Combine(ProgramsFolder, name + ".nc");
    Directory.CreateDirectory(ProgramsFolder);
    if (!File.Exists(path))
      File.WriteAllText(path, $"%\r\n{name} ({item.Code})\r\n(аргументы: A #1, B #2, C #3, X #24, Y #25, Z #26 ...)\r\nM99\r\n%\r\n", new System.Text.UTF8Encoding(false));
    Status = $"Создан файл программы {path}.";
    LoadPrograms();
    WatchLogic();
    return path;
  }

  /// <summary>
  /// Copies the logic files and the programs of the machine the user edits to the build as soon as they are saved:
  /// the CAM system reads them next to the interpreter DLL at the next calculation.
  /// </summary>
  private void WatchLogic()
  {
    foreach (FileSystemWatcher watcher in _watchers)
      watcher.Dispose();
    _watchers.Clear();
    if (_context.ConfigurationFolder is not { } root || _builtSnci == null)
      return;

    foreach (var (folder, filter) in new[] { (Path.Combine(root, "Logic"), "*.logic"), (ProgramsFolder, "*") })
    {
      if (!Directory.Exists(folder) || SameFolder(root, Path.GetDirectoryName(_builtSnci)!))
        continue;
      var watcher = new FileSystemWatcher(folder, filter) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName };
      watcher.Changed += (_, e) => CopyEditedToBuild(e.FullPath);
      watcher.Created += (_, e) => CopyEditedToBuild(e.FullPath);
      watcher.Renamed += (_, e) => CopyEditedToBuild(e.FullPath);
      watcher.EnableRaisingEvents = true;
      _watchers.Add(watcher);
    }
  }

  /// <summary>Called on a thread of the watcher: a failure is shown in the status bar, it must not end the editor.</summary>
  private void CopyEditedToBuild(string path)
  {
    try
    {
      CopyToBuild(path);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        Status = $"Файл {Path.GetFileName(path)} не скопирован в сборку: {ex.Message}. Сохраните настройку ещё раз.");
    }
  }

  /// <summary>Copies a file of the configuration folder to the same place next to the built interpreter.</summary>
  private void CopyToBuild(string path)
  {
    if (_builtSnci == null || _context.ConfigurationFolder is not { } root || !File.Exists(path))
      return;

    string relative = Path.GetRelativePath(root, path);
    string target = Path.Combine(Path.GetDirectoryName(_builtSnci)!, relative);
    if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
      return;

    // the text editor may still hold the file for a moment after it saves
    for (int attempt = 0; ; attempt++)
    {
      try
      {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(path, target, overwrite: true);
        return;
      }
      catch (IOException) when (attempt < 5)
      {
        Thread.Sleep(100);
      }
    }
  }

  private static bool SameFolder(string left, string right) =>
    string.Equals(Path.GetFullPath(left).TrimEnd('\\'), Path.GetFullPath(right).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

  private void OnItemChanged()
  {
    SetDirty(true);
    if (_filter.Value == SourceFilter.Changed)
      Status = "Список «Изменённые» обновится при смене фильтра или поиска.";
  }

  private void SetDirty(bool dirty)
  {
    _dirty = dirty;
    OnPropertyChanged(nameof(IsDirty));
    OnPropertyChanged(nameof(Title));
  }

  private void BuildTree()
  {
    IEnumerable<CommandItem> visible = _items.Where(i => i.Matches(_search.Trim()) && _filter.Value switch
    {
      SourceFilter.Interpreter => i.Command != null || i.IsParsed || i.IsMacroCommand,
      SourceFilter.Changed => i.Mode != ExecutionMode.Standard || i.ArgumentsChanged,
      SourceFilter.NotInInterpreter => i.Command == null && !i.IsMacroCommand && !i.IsParsed,
      _ => true,
    });

    var list = visible.ToList();
    Tree.Clear();
    var custom = list.Where(i => i.IsCustom).ToList();
    list = list.Where(i => !i.IsCustom).ToList();
    var gCodes = list.Where(i => i.Kind == CommandKind.G).ToList();
    if (gCodes.Count > 0)
    {
      var groups = gCodes
        .GroupBy(i => i.Group)
        .OrderBy(g => g.Key == ControlReference.NoGroup ? int.MaxValue : g.Key)
        .Select(g => new TreeNode($"{_context.Reference.GroupName(g.Key)} ({g.Count()})", g));
      Tree.Add(new TreeNode($"Команды G ({gCodes.Count})", groups));
    }

    AddNode(list, CommandKind.M, "Команды M");
    AddNode(list, CommandKind.Address, "Адреса");
    AddGroupedNode(list, CommandKind.Word, "Слова");
    AddGroupedNode(list, CommandKind.Cycle, "Циклы");
    if (custom.Count > 0)
      Tree.Add(new TreeNode($"Свои команды ({custom.Count})", custom));
  }

  /// <summary>A node of a kind with sub-nodes by the groups of the reference, when its commands have groups.</summary>
  private void AddGroupedNode(List<CommandItem> list, CommandKind kind, string title)
  {
    var items = list.Where(i => i.Kind == kind).ToList();
    if (items.Count == 0)
      return;
    if (items.All(i => i.Group == ControlReference.NoGroup))
    {
      Tree.Add(new TreeNode($"{title} ({items.Count})", items));
      return;
    }

    var groups = items
      .GroupBy(i => i.Group)
      .OrderBy(g => g.Key == ControlReference.NoGroup ? int.MaxValue : g.Key)
      .Select(g => new TreeNode($"{(g.Key == ControlReference.NoGroup ? "Другие" : _context.Reference.GroupName(g.Key))} ({g.Count()})", g));
    Tree.Add(new TreeNode($"{title} ({items.Count})", groups));
  }

  private void AddNode(List<CommandItem> list, CommandKind kind, string title)
  {
    var items = list.Where(i => i.Kind == kind).ToList();
    if (items.Count > 0)
      Tree.Add(new TreeNode($"{title} ({items.Count})", items));
  }

  /// <summary>
  /// The <c>.snci</c> of the build: the selected file when the DLL is next to it, otherwise the newest copy under
  /// <c>bin</c> with its DLL.
  /// </summary>
  private static string? FindBuiltSnci(string snciPath)
  {
    if (HasDll(snciPath))
      return snciPath;

    string bin = Path.Combine(Path.GetDirectoryName(snciPath)!, "bin");
    if (!Directory.Exists(bin))
      return null;

    return Directory.EnumerateFiles(bin, Path.GetFileName(snciPath), SearchOption.AllDirectories)
      .Where(HasDll)
      .OrderByDescending(File.GetLastWriteTimeUtc)
      .FirstOrDefault();
  }

  private static bool HasDll(string snciPath)
  {
    string? dll = XDocument.Load(snciPath).Root?.Element("LibraryFileName_Net")?.Value;
    return dll != null && File.Exists(Path.Combine(Path.GetDirectoryName(snciPath)!, dll));
  }
}
