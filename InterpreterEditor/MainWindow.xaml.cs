using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;

namespace InterpreterEditor;

/// <summary>The main window: the command list and the card of the selected command.</summary>
public partial class MainWindow : Window
{
  /// <summary>Opens a <c>.snci</c> file.</summary>
  public static readonly RoutedUICommand OpenCommand = new("Открыть", nameof(OpenCommand), typeof(MainWindow));

  /// <summary>Saves the configuration.</summary>
  public static readonly RoutedUICommand SaveCommand = new("Сохранить", nameof(SaveCommand), typeof(MainWindow));

  /// <summary>Drops the unsaved changes: the configuration is read from its file again.</summary>
  public static readonly RoutedUICommand RevertCommand = new("Отменить изменения", nameof(RevertCommand), typeof(MainWindow));

  /// <summary>Adds a command of the user.</summary>
  public static readonly RoutedUICommand AddCommand = new("Добавить команду", nameof(AddCommand), typeof(MainWindow));

  /// <summary>Removes the selected command of the user.</summary>
  public static readonly RoutedUICommand RemoveCommand = new("Удалить команду", nameof(RemoveCommand), typeof(MainWindow));

  /// <summary>Reads the interpreter again, after it was rebuilt.</summary>
  public static readonly RoutedUICommand ReloadCommand = new("Перечитать", nameof(ReloadCommand), typeof(MainWindow));

  private readonly MainViewModel _model = new();

  /// <summary>Creates the window and opens the interpreter of the previous session.</summary>
  public MainWindow()
  {
    InitializeComponent();
    DataContext = _model;
    Loaded += (_, _) => Run(_model.OpenLast);
    // back from the text editor: the logic files may have changed
    Activated += (_, _) => _model.RefreshLogic();
  }

  private void OnOpen(object sender, ExecutedRoutedEventArgs e)
  {
    if (!ConfirmDiscard())
      return;

    var dialog = new OpenFileDialog
    {
      Title = "Файл .snci интерпретатора",
      Filter = "Интерпретатор (*.snci)|*.snci",
      InitialDirectory = _model.SnciFolder ?? "",
    };
    if (dialog.ShowDialog(this) == true)
      Run(() => _model.Open(dialog.FileName));
  }

  private void CanSave(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _model.IsOpen && _model.IsDirty;

  private void OnSave(object sender, ExecutedRoutedEventArgs e) => TrySave();

  private void CanRevert(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _model.IsOpen && _model.IsDirty;

  private void OnRevert(object sender, ExecutedRoutedEventArgs e)
  {
    if (MessageBox.Show(this, "Отменить все несохранённые изменения?", "Редактор интерпретатора",
          MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
      Run(_model.Reload);
  }

  private void OnAddCommand(object sender, ExecutedRoutedEventArgs e) =>
    new AddCommandWindow(_model.AddCustom) { Owner = this }.ShowDialog();

  private void CanRemove(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _model.Selected?.IsCustom == true;

  private void OnRemoveCommand(object sender, ExecutedRoutedEventArgs e)
  {
    if (_model.Selected is { IsCustom: true } item &&
        MessageBox.Show(this, $"Удалить команду {item.Code}?", "Редактор интерпретатора",
          MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
      _model.RemoveCustom(item);
  }

  private void CanReload(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _model.IsOpen;

  private void OnReload(object sender, ExecutedRoutedEventArgs e)
  {
    if (ConfirmDiscard())
      Run(_model.Reload);
  }

  /// <summary>Saves; says why when a setting is incomplete or the file cannot be written.</summary>
  private bool TrySave()
  {
    try
    {
      if (_model.Save())
        return true;

      MessageBox.Show(this, _model.Status, "Не сохранено", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
    {
      MessageBox.Show(this, ex.Message, "Не сохранено", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    return false;
  }

  private void OnAddArgument(object sender, RoutedEventArgs e)
  {
    if (_model.Selected is not { } item)
      return;

    string? problem = item.AddArgument(NewArgumentAddress.Text, NewArgumentDescription.Text);
    ArgumentProblem.Text = problem ?? "";
    if (problem == null)
    {
      NewArgumentAddress.Clear();
      NewArgumentDescription.Clear();
    }

    NewArgumentAddress.Focus();
  }

  private void OnRemoveArgument(object sender, RoutedEventArgs e)
  {
    if (_model.Selected is { } item && (sender as FrameworkElement)?.DataContext is ArgumentItem argument)
      item.RemoveArgument(argument);
  }

  private void OnOpenProgram(object sender, RoutedEventArgs e)
  {
    if (_model.Selected is not { } item)
      return;

    try
    {
      if (_model.PrepareProgramFile(item) is { } path)
        OpenFile(path, null);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
    {
      MessageBox.Show(this, $"{ex.Message}\n\nПрограмма: {_model.LogicEditorName}. Выберите другую кнопкой у «Своя логика».",
        "Программа станка", MessageBoxButton.OK, MessageBoxImage.Error);
    }
  }

  private void OnOpenProgramsFolder(object sender, RoutedEventArgs e)
  {
    try
    {
      _model.OpenProgramsFolder();
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
    {
      MessageBox.Show(this, ex.Message, "Папка программ", MessageBoxButton.OK, MessageBoxImage.Error);
    }
  }

  private void OnOpenLogic(object sender, RoutedEventArgs e)
  {
    if (_model.Selected is not { } item)
      return;

    try
    {
      if (_model.PrepareLogicFile(item) is { } path)
        OpenFile(path, item);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
    {
      MessageBox.Show(this, $"{ex.Message}\n\nПрограмма: {_model.LogicEditorName}. Выберите другую кнопкой справа.",
        "Файл логики", MessageBoxButton.OK, MessageBoxImage.Error);
    }
  }

  private void OnOpenPreprocess(object sender, RoutedEventArgs e)
  {
    try
    {
      if (_model.PreparePreprocessFile() is not { } path)
        return;
      if (_model.LogicEditor is { } editor)
        TextEditors.Open(editor, path);
      else
        CodeEditorWindow.ShowPreprocess(this, path, _model.RefreshLogic);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
    {
      MessageBox.Show(this, ex.Message, "Предобработка кадров", MessageBoxButton.OK, MessageBoxImage.Error);
    }
  }

  private void OnTurnPreprocessOff(object sender, RoutedEventArgs e) => _model.TurnPreprocessOff();

  /// <summary>Opens a logic file (<paramref name="command"/> given) or a program in the chosen editor.</summary>
  private void OpenFile(string path, CommandItem? command)
  {
    if (_model.LogicEditor is { } editor)
      TextEditors.Open(editor, path);
    else
      CodeEditorWindow.Show(this, path, command, _model.RefreshLogic);
  }

  /// <summary>Shows the choice of the program for the logic files: the built-in editor, the editors found, any other program.</summary>
  private void OnChooseLogicEditor(object sender, RoutedEventArgs e)
  {
    var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
    string? current = _model.LogicEditor;
    menu.Items.Add(EditorItem("Встроенный редактор (подсветка и проверка)", null, current == null));
    foreach (TextEditor editor in TextEditors.Installed())
      menu.Items.Add(EditorItem(editor.Name, editor.Path, string.Equals(editor.Path, current, StringComparison.OrdinalIgnoreCase)));
    if (current != null && !TextEditors.Installed().Any(t => string.Equals(t.Path, current, StringComparison.OrdinalIgnoreCase)))
      menu.Items.Add(EditorItem(_model.LogicEditorName, current, true));

    menu.Items.Add(new Separator());
    var other = new MenuItem { Header = "Другая программа…" };
    other.Click += (_, _) =>
    {
      var dialog = new OpenFileDialog { Title = "Программа для файлов логики", Filter = "Программы (*.exe)|*.exe" };
      if (dialog.ShowDialog(this) == true)
        _model.SetLogicEditor(dialog.FileName);
    };
    menu.Items.Add(other);
    menu.IsOpen = true;
  }

  private MenuItem EditorItem(string name, string? path, bool isCurrent)
  {
    var item = new MenuItem { Header = name, IsCheckable = true, IsChecked = isCurrent, ToolTip = path ?? "Редактор внутри этой программы" };
    item.Click += (_, _) => _model.SetLogicEditor(path);
    return item;
  }

  /// <summary>Fills «Вид → Справочник стойки»: by CNCSystem, each reference of the folder, none.</summary>
  private void OnReferenceMenuOpened(object sender, RoutedEventArgs e)
  {
    if (e.OriginalSource != ReferenceMenu)
      return;

    ReferenceMenu.Items.Clear();
    ReferenceMenu.Items.Add(ReferenceItem("Автоматически — по CNCSystem из .snci", null, _model.IsReferenceAutomatic));
    ReferenceMenu.Items.Add(new Separator());
    foreach (InterpreterConfig.ControlReference reference in _model.References)
    {
      var item = ReferenceItem(reference.Description.Length > 0 ? $"{reference.Control} — {reference.Description}" : reference.Control,
        reference.Control, !_model.IsReferenceAutomatic && _model.Reference == reference);
      item.ToolTip = reference.Path;
      ReferenceMenu.Items.Add(item);
    }
    if (_model.References.Count == 0)
      ReferenceMenu.Items.Add(new MenuItem { Header = $"В папке {MainViewModel.ReferencesFolder} нет справочников", IsEnabled = false });
    ReferenceMenu.Items.Add(new Separator());
    ReferenceMenu.Items.Add(ReferenceItem("Без справочника — только команды интерпретатора", "", !_model.IsReferenceAutomatic && _model.Reference.IsEmpty));
  }

  private MenuItem ReferenceItem(string header, string? control, bool isCurrent)
  {
    var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = isCurrent };
    item.Click += (_, _) =>
    {
      if (_model.SetReference(control) is { } problem)
        MessageBox.Show(this, problem, "Справочник стойки", MessageBoxButton.OK, MessageBoxImage.Information);
    };
    return item;
  }

  private void OnShowWarnings(object sender, RoutedEventArgs e) =>
    MessageBox.Show(this, _model.Warnings.Length > 0 ? _model.Warnings : "Предупреждений нет.", "Предупреждения",
      MessageBoxButton.OK, MessageBoxImage.Information);

  private void OnTreeSelection(object sender, RoutedPropertyChangedEventArgs<object> e)
  {
    if (e.NewValue is CommandItem item)
      _model.Selected = item;
  }

  /// <summary>Hides the overflow arrow of the tool bar: all its buttons always fit.</summary>
  private void OnToolBarLoaded(object sender, RoutedEventArgs e)
  {
    if (sender is ToolBar toolBar && toolBar.Template.FindName("OverflowGrid", toolBar) is FrameworkElement overflow)
      overflow.Visibility = Visibility.Collapsed;
  }

  private void OnExit(object sender, RoutedEventArgs e) => Close();

  private void OnClosing(object? sender, CancelEventArgs e) => e.Cancel = !ConfirmDiscard();

  /// <summary>Asks what to do with unsaved changes; <c>false</c> cancels the action.</summary>
  private bool ConfirmDiscard()
  {
    if (!_model.IsDirty)
      return true;

    MessageBoxResult answer = MessageBox.Show(this, "Сохранить изменения?", "Редактор интерпретатора",
      MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
    return answer switch
    {
      MessageBoxResult.Yes => TrySave(),
      MessageBoxResult.No => true,
      _ => false,
    };
  }

  private void Run(Action action)
  {
    try
    {
      action();
    }
    catch (Exception ex)
    {
      MessageBox.Show(this, ex.GetBaseException().Message, "Не удалось открыть", MessageBoxButton.OK, MessageBoxImage.Error);
    }
  }
}

/// <summary>Shows an element when the value is <c>false</c>.</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
  /// <inheritdoc />
  public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
    value is true ? Visibility.Collapsed : Visibility.Visible;

  /// <inheritdoc />
  public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
    throw new NotSupportedException();
}
