using System.Windows;
using System.Windows.Controls;

namespace InterpreterEditor;

/// <summary>Asks for the code and the description of a command of the user.</summary>
public partial class AddCommandWindow : Window
{
  private readonly Func<string, string, string?> _add;

  /// <summary>Creates the window.</summary>
  /// <param name="add">Adds the command; returns why it cannot be added, or <c>null</c>.</param>
  public AddCommandWindow(Func<string, string, string?> add)
  {
    _add = add;
    InitializeComponent();
  }

  private void OnTextChanged(object sender, TextChangedEventArgs e)
  {
    AddButton.IsEnabled = CodeBox.Text.Trim().Length > 0;
    ProblemText.Text = "";
  }

  private void OnAdd(object sender, RoutedEventArgs e)
  {
    if (_add(CodeBox.Text, DescriptionBox.Text) is { } problem)
    {
      ProblemText.Text = problem;
      CodeBox.Focus();
      CodeBox.SelectAll();
      return;
    }

    DialogResult = true;
  }
}
