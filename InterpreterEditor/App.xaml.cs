using System.Windows;
using System.Windows.Threading;

namespace InterpreterEditor;

/// <summary>The editor application.</summary>
public partial class App : Application
{
  private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
  {
    MessageBox.Show(e.Exception.GetBaseException().Message, "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
    e.Handled = true;
  }
}
