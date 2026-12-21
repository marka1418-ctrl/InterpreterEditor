using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Rendering;
using InterpreterConfig;
using CodeView = ICSharpCode.AvalonEdit.TextEditor;

namespace InterpreterEditor;

/// <summary>
/// The editor of a logic file or of a program of the machine, built into the configuration editor: colours the
/// words, checks the logic while it is typed, lists what can be written and inserts it.
/// </summary>
public sealed class CodeEditorWindow : Window
{
  /// <summary>The windows open now, by file: a file is opened once.</summary>
  private static readonly Dictionary<string, CodeEditorWindow> OpenWindows = new(StringComparer.OrdinalIgnoreCase);

  private readonly string _path;
  private readonly CommandItem? _command;
  /// <summary>The file is the preprocessing of blocks: its own statements and the check on a block.</summary>
  private readonly bool _preprocess;
  private readonly TextBox _sample = new() { FontFamily = new FontFamily("Consolas"), FontSize = 14, Text = "N10 G0 (UAO,1) X0 Y0", Margin = new Thickness(6, 0, 6, 0) };
  private readonly TextBlock _sampleResult = new() { FontFamily = new FontFamily("Consolas"), FontSize = 14, Margin = new Thickness(6, 0, 6, 0), TextWrapping = TextWrapping.Wrap };
  private readonly Action _saved;
  private readonly CodeView _editor = new();
  private readonly TextBlock _check = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 4, 6, 4) };
  private readonly Border _checkBar = new();
  private readonly DispatcherTimer _checkTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
  private readonly ErrorLineRenderer _errorLine = new();
  private CompletionWindow? _completion;
  private DateTime _written;
  private bool _dirty;
  private int _errorLineNumber;

  /// <summary>Opens a file in the editor, or activates the window it is already open in.</summary>
  /// <param name="owner">The main window.</param>
  /// <param name="path">The file.</param>
  /// <param name="command">The command of a logic file; <c>null</c> for a program of the machine.</param>
  /// <param name="saved">Called after the file is written: the card reads it again.</param>
  public static void Show(Window owner, string path, CommandItem? command, Action saved)
  {
    if (OpenWindows.TryGetValue(path, out CodeEditorWindow? window))
    {
      if (window.WindowState == WindowState.Minimized)
        window.WindowState = WindowState.Normal;
      window.Activate();
      return;
    }

    window = new CodeEditorWindow(path, command, false, saved) { Owner = owner };
    OpenWindows[path] = window;
    window.Show();
  }

  /// <summary>Opens the file of the preprocessing of blocks, or activates the window it is already open in.</summary>
  public static void ShowPreprocess(Window owner, string path, Action saved)
  {
    if (OpenWindows.TryGetValue(path, out CodeEditorWindow? window))
    {
      if (window.WindowState == WindowState.Minimized)
        window.WindowState = WindowState.Normal;
      window.Activate();
      return;
    }

    window = new CodeEditorWindow(path, null, true, saved) { Owner = owner };
    OpenWindows[path] = window;
    window.Show();
  }

  /// <summary>Whether the text is a logic: of a command or the preprocessing of blocks.</summary>
  private bool IsLogic => _command != null || _preprocess;

  private CodeEditorWindow(string path, CommandItem? command, bool preprocess, Action saved)
  {
    _path = path;
    _command = command;
    _preprocess = preprocess;
    _saved = saved;
    Width = 1000;
    Height = 700;
    WindowStartupLocation = WindowStartupLocation.CenterOwner;
    ShowInTaskbar = true;

    _editor.FontFamily = new FontFamily("Consolas");
    _editor.FontSize = 14;
    _editor.ShowLineNumbers = true;
    _editor.Options.ConvertTabsToSpaces = true;
    _editor.Options.IndentationSize = 2;
    _editor.Options.HighlightCurrentLine = true;
    _editor.SyntaxHighlighting = Highlighting(command != null || preprocess ? LogicSyntax : ProgramSyntax);
    _editor.TextArea.TextView.BackgroundRenderers.Add(_errorLine);
    _editor.TextChanged += (_, _) => OnTextChanged();
    _editor.TextArea.TextEntered += OnTextEntered;
    _editor.TextArea.TextEntering += OnTextEntering;
    _editor.TextArea.Caret.PositionChanged += (_, _) => UpdateTitle();

    _checkTimer.Tick += (_, _) => { _checkTimer.Stop(); CheckText(); };
    _checkBar.Child = _check;
    _checkBar.Cursor = Cursors.Hand;
    _checkBar.MouseLeftButtonUp += (_, _) => GoToError();
    _checkBar.ToolTip = "Щёлкните — перейти к строке с ошибкой";

    var save = new Button { Content = "Сохранить (Ctrl+S)", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 6, 0) };
    save.Click += (_, _) => Save();
    var toolbar = new DockPanel { Margin = new Thickness(6) };
    toolbar.Children.Add(save);
    toolbar.Children.Add(new TextBlock
    {
      Text = preprocess
        ? "Правила для каждого кадра УП до чтения.  Ctrl+Пробел — подсказка;  внизу — проверка на кадре."
        : command != null
        ? "Ctrl+Пробел — подсказка;  двойной щелчок в списке справа — вставить."
        : "Ctrl+Пробел — подсказка слов Fanuc;  двойной щелчок в списке справа — вставить.",
      Foreground = Brushes.Gray,
      VerticalAlignment = VerticalAlignment.Center,
    });

    var root = new DockPanel();
    DockPanel.SetDock(toolbar, Dock.Top);
    root.Children.Add(toolbar);
    if (preprocess)
    {
      var sample = new Grid { Margin = new Thickness(6, 4, 6, 4) };
      sample.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
      sample.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
      sample.RowDefinitions.Add(new RowDefinition());
      sample.RowDefinitions.Add(new RowDefinition());
      var label = new TextBlock { Text = "Проверить на кадре:", VerticalAlignment = VerticalAlignment.Center };
      var arrow = new TextBlock { Text = "Интерпретатор прочтёт:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
      Grid.SetRow(arrow, 1);
      Grid.SetColumn(_sample, 1);
      Grid.SetColumn(_sampleResult, 1);
      Grid.SetRow(_sampleResult, 1);
      _sampleResult.Margin = new Thickness(8, 4, 6, 0);
      sample.Children.Add(label);
      sample.Children.Add(_sample);
      sample.Children.Add(arrow);
      sample.Children.Add(_sampleResult);
      _sample.TextChanged += (_, _) => CheckText();
      DockPanel.SetDock(sample, Dock.Bottom);
      root.Children.Add(sample);
    }
    if (command != null || preprocess)
    {
      DockPanel.SetDock(_checkBar, Dock.Bottom);
      root.Children.Add(_checkBar);
    }

    var palette = Palette();
    DockPanel.SetDock(palette, Dock.Right);
    root.Children.Add(palette);
    root.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(0, 1, 1, 1), Child = _editor });
    Content = root;

    CommandBindings.Add(new CommandBinding(ApplicationCommands.Save, (_, _) => Save()));
    InputBindings.Add(new KeyBinding(ApplicationCommands.Save, Key.S, ModifierKeys.Control));
    _editor.TextArea.KeyDown += (_, e) =>
    {
      if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
      {
        e.Handled = true;
        ShowCompletion(WordBeforeCaret().Length);
      }
    };

    Load();
    Activated += (_, _) => ReloadIfChangedOutside();
    Closing += (_, e) => e.Cancel = !ConfirmClose();
    Closed += (_, _) => OpenWindows.Remove(_path);
    Loaded += (_, _) => _editor.Focus();
  }

  private void Load()
  {
    string text = File.Exists(_path) ? File.ReadAllText(_path) : "";
    _editor.Document.Text = text;
    _editor.Document.UndoStack.ClearAll();
    _written = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : DateTime.MinValue;
    _dirty = false;
    UpdateTitle();
    CheckText();
  }

  /// <summary>The file was changed in another program while it is not changed here: it is read again.</summary>
  private void ReloadIfChangedOutside()
  {
    DateTime written = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : DateTime.MinValue;
    if (written == _written)
      return;
    if (!_dirty || MessageBox.Show(this, "Файл изменён в другой программе. Прочитать его заново? Изменения здесь пропадут.",
          Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
      Load();
    else
      _written = written;
  }

  private bool Save()
  {
    try
    {
      // the files of the interpreter: UTF-8 without BOM, CRLF
      string text = _editor.Document.Text.Replace("\r\n", "\n").Replace("\n", "\r\n");
      Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
      File.WriteAllText(_path, text, new UTF8Encoding(false));
      _written = File.GetLastWriteTimeUtc(_path);
      _dirty = false;
      UpdateTitle();
      _saved();
      return true;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      MessageBox.Show(this, ex.Message, "Не сохранено", MessageBoxButton.OK, MessageBoxImage.Error);
      return false;
    }
  }

  private bool ConfirmClose()
  {
    if (!_dirty)
      return true;
    return MessageBox.Show(this, "Сохранить изменения?", Title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
    {
      MessageBoxResult.Yes => Save(),
      MessageBoxResult.No => true,
      _ => false,
    };
  }

  private void OnTextChanged()
  {
    if (!_dirty)
    {
      _dirty = true;
      UpdateTitle();
    }
    _checkTimer.Stop();
    _checkTimer.Start();
  }

  private void UpdateTitle()
  {
    string what = _preprocess ? "Предобработка кадров" : _command != null ? $"Логика {_command.Code}" : $"Программа {Path.GetFileName(_path)}";
    var caret = _editor.TextArea.Caret;
    Title = $"{what}{(_dirty ? " *" : "")} — строка {caret.Line}, позиция {caret.Column} — {_path}";
  }

  /// <summary>Checks the logic with the arguments of the command; the error and its line are shown.</summary>
  private void CheckText()
  {
    if (!IsLogic)
      return;

    string result = "";
    var problem = _preprocess ? CheckPreprocessText(_editor.Document.Text, _sample.Text, out result) : _command!.CheckLogicText(_editor.Document.Text);
    if (_preprocess)
    {
      _sampleResult.Text = problem == null ? result : "— (сначала исправьте ошибку)";
      _sampleResult.Foreground = problem == null && result != _sample.Text ? Brushes.DarkBlue : Brushes.Gray;
    }
    _errorLineNumber = problem?.Line ?? 0;
    _errorLine.Line = _errorLineNumber;
    _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    _check.Text = problem?.Message ?? (_preprocess
      ? "Ошибок нет. Сохраните файл и настройку команд — интерпретатор будет менять кадры по этим правилам."
      : "Ошибок нет. Сохраните файл — интерпретатор будет выполнять эту логику.");
    _checkBar.Background = problem == null ? new SolidColorBrush(Color.FromRgb(0xE4, 0xF4, 0xE4)) : new SolidColorBrush(Color.FromRgb(0xFB, 0xE0, 0xE0));
    _check.Foreground = problem == null ? Brushes.DarkGreen : new SolidColorBrush(Color.FromRgb(0xB0, 0x20, 0x20));
  }

  /// <summary>Checks the preprocessing of blocks and runs it on the sample block.</summary>
  private static (int Line, string Message)? CheckPreprocessText(string text, string sample, out string result)
  {
    result = sample;
    string? problem;
    var messages = new List<string>();
    try
    {
      CommandLogic logic = CommandLogic.Parse(text);
      problem = logic.CheckPreprocess();
      if (problem == null)
      {
        result = logic.Preprocess(sample, new SampleHost(messages));
        if (messages.Count > 0)
          result += "    (" + string.Join("; ", messages) + ")";
      }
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

  /// <summary>The messages of the preprocessing on the sample block.</summary>
  private sealed class SampleHost(List<string> messages) : ILogicHost
  {
    public void Dwell(double seconds) { }

    public void CallMethod(string name) { }

    public void Origin(double number) { }

    public void Warning(string text) => messages.Add("предупреждение: " + text);

    public void Error(string text) => messages.Add("ошибка: " + text);
  }

  private void GoToError()
  {
    if (_errorLineNumber < 1 || _errorLineNumber > _editor.Document.LineCount)
      return;
    DocumentLine line = _editor.Document.GetLineByNumber(_errorLineNumber);
    _editor.TextArea.Caret.Offset = line.Offset;
    _editor.ScrollToLine(_errorLineNumber);
    _editor.Focus();
  }

  // ---------------------------------------------------------------- what can be written

  /// <summary>An entry of the list: what is inserted, its name and what it does.</summary>
  private sealed record Entry(string Name, string Insert, string Description);

  private IEnumerable<(string Group, IReadOnlyList<Entry> Entries)> Entries()
  {
    if (_preprocess)
    {
      yield return ("Команды предобработки", PreprocessEntries);
      yield break;
    }

    if (_command == null)
    {
      yield return ("Макрокоманды Fanuc", ProgramEntries);
      yield break;
    }

    yield return ("Команды", LogicEntries);
    var arguments = _command.Arguments
      .Select(a => new Entry(a.Address, a.Address,
        $"{a.Description}{(a.Description.Length > 0 ? " — " : "")}{ArgumentItem.UnitChoices.First(u => u.Unit == a.Unit).Title}"))
      .ToList();
    yield return ($"Аргументы {_command.Code}", arguments.Count > 0
      ? arguments
      : [new Entry("(нет)", "", "У команды нет аргументов — добавьте их в таблицу аргументов в карточке команды.")]);
    yield return ("Действия (Call)", _command.LogicMethods.OrderBy(m => m, StringComparer.Ordinal)
      .Select(m => new Entry(m, "Call " + m, MethodDescription(m))).ToList());
  }

  /// <summary>The statements of the logic; <c>|</c> is where the caret stands after the insert.</summary>
  private static readonly IReadOnlyList<Entry> LogicEntries =
  [
    new("if … then", "if | then", "Если условие выполнено — команда после then."),
    new("else if … then", "else if | then", "Иначе, если другое условие выполнено."),
    new("else", "else\r\n  |", "Иначе — когда ни одно условие не выполнено."),
    new("begin … end", "begin\r\n  |\r\nend", "Несколько команд там, где можно одну (после then или else)."),
    new("Defined(X)", "Defined(|)", "Условие: аргумент записан в кадре."),
    new("not", "not ", "Условие наоборот: not Defined(P) — P в кадре нет."),
    new("and", " and ", "Оба условия: (P > 0) and (P < 49)."),
    new("or", " or ", "Хотя бы одно условие: (P < 1) or (P > 48)."),
    new("Delay", "Delay |", "Пауза: Delay X — время из аргумента X в его единицах; Delay 2.5 — 2,5 с."),
    new("Call", "Call |", "Действие интерпретатора (список ниже): Call CoolantOn."),
    new("Origin", "Origin |", "Система координат проекта с этим номером, как G54: Origin 54, Origin P + 100."),
    new("Warning", "Warning \"|\"", "Предупреждение в ENCY, расчёт продолжается."),
    new("Error", "Error \"|\"", "Ошибка в ENCY."),
    new("program … end", "program |\r\n\r\nend", "Начало и конец логики (по желанию): program G54.1 … end."),
    new("! комментарий", "! ", "Всё после ! до конца строки — комментарий."),
  ];

  /// <summary>The statements of the preprocessing of blocks; <c>|</c> is where the caret stands after the insert.</summary>
  private static readonly IReadOnlyList<Entry> PreprocessEntries =
  [
    new("Replace \"…\", \"…\"", "Replace \"|\", \"\"", "Заменить текст в кадре (все вхождения, регистр букв не важен)."),
    new("Replace с числом", "Replace \"(UAO,{N})\", \"G{N + 53}\"|", "{N} в образце — любое число; в замене {N} — как записано, {N + 53} — вычисленное."),
    new("if Contains(…) then", "if Contains(\"|\") then ", "Если текст есть в кадре."),
    new("else", "else\r\n  |", "Иначе."),
    new("begin … end", "begin\r\n  |\r\nend", "Несколько команд там, где можно одну."),
    new("not", "not ", "Условие наоборот: not Contains(\"G\")."),
    new("and", " and ", "Оба условия."),
    new("or", " or ", "Хотя бы одно условие."),
    new("Warning", "Warning \"|\"", "Предупреждение в ENCY (один раз на текст)."),
    new("Error", "Error \"|\"", "Ошибка в ENCY."),
    new("! комментарий", "! ", "Всё после ! до конца строки — комментарий."),
  ];

  /// <summary>The words of the macro language of Fanuc.</summary>
  private static readonly IReadOnlyList<Entry> ProgramEntries =
  [
    new("IF [ ] GOTO n", "IF [|] GOTO ", "Переход на кадр Nn, если условие выполнено."),
    new("IF [ ] THEN", "IF [|] THEN ", "Одно присваивание, если условие выполнено."),
    new("WHILE [ ] DO1 … END1", "WHILE [|] DO1\r\nEND1", "Цикл, пока условие выполнено (DO1…DO3)."),
    new("GOTO n", "GOTO |", "Переход на кадр Nn."),
    new("#1 = …", "#| = ", "Присваивание переменной."),
    new("EQ NE GT GE LT LE", " EQ ", "Сравнения: =, ≠, >, ≥, <, ≤."),
    new("AND OR XOR", " AND ", "Логика и побитовые операции."),
    new("SIN COS TAN", "SIN[|]", "Тригонометрия, углы в градусах (ASIN, ACOS, ATAN[a]/[b] тоже есть)."),
    new("SQRT ABS ROUND FIX FUP", "SQRT[|]", "Корень, модуль, округление, отбросить дробь, вверх."),
    new("LN EXP POW MOD", "MOD[|]", "Логарифм, экспонента, степень, остаток."),
    new("G65 P… L…", "G65 P| ", "Вызов макропрограммы с аргументами A B C … (A→#1, B→#2 …)."),
    new("M98 P…", "M98 P|", "Вызов подпрограммы."),
    new("M99", "M99", "Конец подпрограммы, возврат."),
    new("#3000 = n (текст)", "#3000 = | ()", "Тревога: программа останавливается."),
    new("#3006 = n (текст)", "#3006 = | ()", "Останов с сообщением."),
    new("( комментарий )", "(|)", "Комментарий."),
  ];

  private static string MethodDescription(string method) => method switch
  {
    "CoolantOn" => "Охлаждение включить (как M8).",
    "CoolantOff" => "Охлаждение выключить (как M9).",
    "CoolantMist" => "Охлаждение туманом.",
    "CoolantThroughTool" => "Охлаждение через инструмент.",
    "SpindleStop" => "Шпиндель остановить (как M5).",
    "SpindleCW" => "Шпиндель по часовой (как M3), обороты — S кадра.",
    "SpindleCCW" => "Шпиндель против часовой (как M4), обороты — S кадра.",
    "SpindleOrient" => "Ориентация шпинделя (как M19).",
    "LengthCompensationOff" => "Отмена коррекции на длину (как G49).",
    "RadiusCompensationOff" => "Отмена коррекции на радиус (как G40).",
    "ProgramStop" => "Останов программы (как M0).",
    "OptionalStop" => "Останов по выбору (как M1).",
    "ProgramEnd" => "Конец программы (как M30).",
    "AxesBrakesAuto" => "Тормоза осей — автоматически: ENCY зажимает ось, пока она стоит, и разжимает перед ходом.",
    "AxesBrakesOff" => "Тормоза осей — выключить: зажим и разжим осей не выводятся.",
    _ => "Действие интерпретатора.",
  };

  private FrameworkElement Palette()
  {
    var list = new ListBox { Width = 290, BorderThickness = new Thickness(0, 1, 0, 1) };
    foreach (var (group, entries) in Entries())
    {
      list.Items.Add(new ListBoxItem
      {
        Content = new TextBlock { Text = group, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 2) },
        IsEnabled = false,
        Focusable = false,
      });
      foreach (Entry entry in entries)
      {
        var row = new StackPanel { Margin = new Thickness(6, 1, 0, 1) };
        row.Children.Add(new TextBlock { Text = entry.Name, FontFamily = new FontFamily("Consolas"), FontWeight = FontWeights.SemiBold });
        row.Children.Add(new TextBlock { Text = entry.Description, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap, FontSize = 11 });
        var item = new ListBoxItem { Content = row, Tag = entry, ToolTip = "Двойной щелчок — вставить" };
        item.MouseDoubleClick += (_, _) => Insert(entry);
        list.Items.Add(item);
      }
    }

    ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
    return list;
  }

  /// <summary>Inserts an entry at the caret, the caret where <c>|</c> is.</summary>
  private void Insert(Entry entry)
  {
    if (entry.Insert.Length == 0)
      return;
    string text = entry.Insert;
    // an action after "Call " already written: only its name
    if (text.StartsWith("Call ", StringComparison.Ordinal) && text.Length > 5 &&
        TextBeforeCaret().TrimEnd().EndsWith("Call", StringComparison.OrdinalIgnoreCase))
      text = text[5..];

    // the lines of a statement get the indentation of the line of the caret
    DocumentLine line = _editor.Document.GetLineByOffset(_editor.CaretOffset);
    string indent = _editor.Document.GetText(line.Offset, line.Length);
    indent = indent[..(indent.Length - indent.TrimStart().Length)];
    text = text.Replace("\r\n", "\r\n" + indent);

    int caret = text.IndexOf('|');
    text = text.Replace("|", "");
    int start = _editor.SelectionLength > 0 ? _editor.SelectionStart : _editor.CaretOffset;
    _editor.Document.Replace(start, _editor.SelectionLength, text);
    _editor.CaretOffset = start + (caret >= 0 ? caret : text.Length);
    _editor.Focus();
  }

  // ---------------------------------------------------------------- completion

  private string TextBeforeCaret()
  {
    DocumentLine line = _editor.Document.GetLineByOffset(_editor.CaretOffset);
    return _editor.Document.GetText(line.Offset, _editor.CaretOffset - line.Offset);
  }

  private string WordBeforeCaret()
  {
    string before = TextBeforeCaret();
    int start = before.Length;
    while (start > 0 && (char.IsLetterOrDigit(before[start - 1]) || before[start - 1] is '_' or '#'))
      start--;
    return before[start..];
  }

  private void OnTextEntering(object sender, TextCompositionEventArgs e)
  {
    // a sign or a space closes the list and is typed as it is; Enter, Tab or a double click take the word
    if (_completion != null && e.Text.Length > 0 && !char.IsLetterOrDigit(e.Text[0]) && e.Text[0] != '_')
      _completion.Close();
  }

  private void OnTextEntered(object sender, TextCompositionEventArgs e)
  {
    if (_command == null || _completion != null || e.Text != " ")
      return;
    // after "Call " the actions, after "Delay " or "Origin " the arguments
    string previous = TextBeforeCaret().TrimEnd().Split(' ', '\t').LastOrDefault() ?? "";
    if (previous.Equals("Call", StringComparison.OrdinalIgnoreCase) ||
        previous.Equals("Delay", StringComparison.OrdinalIgnoreCase) ||
        previous.Equals("Origin", StringComparison.OrdinalIgnoreCase))
      ShowCompletion(0, previous.ToLowerInvariant());
  }

  /// <summary>Shows the words that can be written here; the word already typed (<paramref name="typed"/> letters) is replaced.</summary>
  private void ShowCompletion(int typed, string? after = null)
  {
    var words = new List<CompletionItem>();
    if (_preprocess)
    {
      foreach (string word in new[] { "Replace", "Contains", "if", "then", "else", "begin", "end", "and", "or", "not", "Warning", "Error" })
        words.Add(new CompletionItem(word, PreprocessEntries.FirstOrDefault(l => l.Name.Contains(word, StringComparison.OrdinalIgnoreCase))?.Description ?? ""));
    }
    else if (_command == null)
    {
      foreach (string word in CommandCode.MacroWords)
        words.Add(new CompletionItem(word, "Слово макроязыка Fanuc."));
    }
    else if (after == "call")
      words.AddRange(_command.LogicMethods.OrderBy(m => m, StringComparer.Ordinal).Select(m => new CompletionItem(m, MethodDescription(m))));
    else
    {
      words.AddRange(_command.Arguments.Select(a =>
        new CompletionItem(a.Address, $"Аргумент {a.Address}: {a.Description} ({ArgumentItem.UnitChoices.First(u => u.Unit == a.Unit).Title})")));
      if (after == null)
      {
        foreach (string word in new[] { "if", "then", "else", "begin", "end", "and", "or", "not", "Defined", "Delay", "Call", "Origin", "Warning", "Error", "program" })
          words.Add(new CompletionItem(word, LogicEntries.FirstOrDefault(l => l.Name.StartsWith(word, StringComparison.OrdinalIgnoreCase))?.Description ?? ""));
        words.AddRange(_command.LogicMethods.OrderBy(m => m, StringComparer.Ordinal).Select(m => new CompletionItem(m, MethodDescription(m))));
      }
    }

    if (words.Count == 0)
      return;
    _completion = new CompletionWindow(_editor.TextArea) { StartOffset = _editor.CaretOffset - typed, Width = 420 };
    foreach (CompletionItem word in words)
      _completion.CompletionList.CompletionData.Add(word);
    _completion.Closed += (_, _) => _completion = null;
    _completion.Show();
    if (typed > 0)
      _completion.CompletionList.SelectItem(WordBeforeCaret());
  }

  private sealed class CompletionItem(string text, string description) : ICompletionData
  {
    public ImageSource? Image => null;

    public string Text => text;

    public object Content => text;

    public object Description => description;

    public double Priority => 0;

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
      textArea.Document.Replace(completionSegment, text);
  }

  // ---------------------------------------------------------------- colours

  /// <summary>Marks the line of the error.</summary>
  private sealed class ErrorLineRenderer : IBackgroundRenderer
  {
    private static readonly Brush Fill = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0x60, 0x60));

    public int Line { get; set; }

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
      if (Line < 1 || Line > textView.Document.LineCount)
        return;
      DocumentLine line = textView.Document.GetLineByNumber(Line);
      foreach (Rect rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, line, extendToFullWidthAtLineEnd: true))
        drawingContext.DrawRectangle(Fill, null, new Rect(0, rect.Top, textView.ActualWidth, rect.Height));
    }
  }

  private static IHighlightingDefinition Highlighting(string xshd)
  {
    using var reader = XmlReader.Create(new StringReader(xshd));
    return HighlightingLoader.Load(reader, HighlightingManager.Instance);
  }

  /// <summary>The colours of the logic: statements, commands, arguments, numbers, texts, comments.</summary>
  private const string LogicSyntax = """
    <SyntaxDefinition name="Logic" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
      <Color name="Comment" foreground="#3A8A3A" fontStyle="italic" />
      <Color name="Text" foreground="#A33A00" />
      <Color name="Statement" foreground="#0033B3" fontWeight="bold" />
      <Color name="Command" foreground="#8A00A0" fontWeight="bold" />
      <Color name="Argument" foreground="#C06000" fontWeight="bold" />
      <Color name="Number" foreground="#007A7A" />
      <RuleSet ignoreCase="true">
        <Span color="Comment" begin="!" />
        <Span color="Text" begin="&quot;" end="&quot;" />
        <Keywords color="Statement">
          <Word>program</Word><Word>end</Word><Word>if</Word><Word>then</Word><Word>else</Word><Word>begin</Word>
          <Word>and</Word><Word>or</Word><Word>not</Word>
        </Keywords>
        <Keywords color="Command">
          <Word>Delay</Word><Word>Call</Word><Word>Origin</Word><Word>Warning</Word><Word>Error</Word><Word>Defined</Word>
          <Word>Replace</Word><Word>Contains</Word>
        </Keywords>
        <Rule color="Number">\b\d+(\.\d*)?|\.\d+</Rule>
        <Rule color="Argument">\b[A-Za-z]\b</Rule>
      </RuleSet>
    </SyntaxDefinition>
    """;

  /// <summary>The colours of a program of Fanuc: comments, numbers of blocks, G, M, variables, words of the macro language.</summary>
  private const string ProgramSyntax = """
    <SyntaxDefinition name="Fanuc" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
      <Color name="Comment" foreground="#3A8A3A" fontStyle="italic" />
      <Color name="Block" foreground="#909090" />
      <Color name="Program" foreground="#000000" fontWeight="bold" />
      <Color name="G" foreground="#0033B3" fontWeight="bold" />
      <Color name="M" foreground="#B00030" fontWeight="bold" />
      <Color name="Variable" foreground="#8A00A0" fontWeight="bold" />
      <Color name="Macro" foreground="#0033B3" fontWeight="bold" />
      <Color name="Address" foreground="#C06000" />
      <RuleSet ignoreCase="true">
        <Span color="Comment" begin="\(" end="\)" />
        <Keywords color="Macro">
          <Word>IF</Word><Word>GOTO</Word><Word>THEN</Word><Word>WHILE</Word><Word>END1</Word><Word>END2</Word><Word>END3</Word>
          <Word>DO1</Word><Word>DO2</Word><Word>DO3</Word><Word>EQ</Word><Word>NE</Word><Word>GT</Word><Word>GE</Word>
          <Word>LT</Word><Word>LE</Word><Word>AND</Word><Word>OR</Word><Word>XOR</Word><Word>MOD</Word><Word>SIN</Word>
          <Word>COS</Word><Word>TAN</Word><Word>ASIN</Word><Word>ACOS</Word><Word>ATAN</Word><Word>SQRT</Word><Word>ABS</Word>
          <Word>ROUND</Word><Word>FIX</Word><Word>FUP</Word><Word>LN</Word><Word>EXP</Word><Word>POW</Word><Word>BIN</Word>
          <Word>BCD</Word><Word>DPRNT</Word><Word>BPRNT</Word><Word>POPEN</Word><Word>PCLOS</Word>
        </Keywords>
        <Rule color="Block">\bN\d+</Rule>
        <Rule color="Program">^\s*[O:]\d+|^%</Rule>
        <Rule color="G">\bG\d+(\.\d+)?</Rule>
        <Rule color="M">\bM\d+</Rule>
        <Rule color="Variable">\#\d+|\#(?=\[)</Rule>
        <Rule color="Address">\b[A-Z](?=[-+.\d\#\[])</Rule>
      </RuleSet>
    </SyntaxDefinition>
    """;
}
