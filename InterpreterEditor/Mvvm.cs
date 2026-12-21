using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace InterpreterEditor;

/// <summary>Base class of the view models: raises <see cref="PropertyChanged"/>.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
  /// <inheritdoc />
  public event PropertyChangedEventHandler? PropertyChanged;

  /// <summary>Raises <see cref="PropertyChanged"/> for a property.</summary>
  protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

  /// <summary>Sets a field and raises <see cref="PropertyChanged"/> when the value changes.</summary>
  protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
  {
    if (EqualityComparer<T>.Default.Equals(field, value))
      return false;

    field = value;
    OnPropertyChanged(name);
    return true;
  }
}
