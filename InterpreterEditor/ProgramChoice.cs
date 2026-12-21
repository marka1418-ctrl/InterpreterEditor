namespace InterpreterEditor;

/// <summary>
/// A program of the machine in the choice of the program to call. Two choices with the same name are equal: when the
/// folder is read again (the window is activated after the editor of the program is closed), the list gets new
/// objects, and the box keeps the chosen program instead of clearing its text.
/// </summary>
public sealed record ProgramChoice(string Name, string Title)
{
  /// <inheritdoc />
  public bool Equals(ProgramChoice? other) => other is not null && string.Equals(Name, other.Name, StringComparison.Ordinal);

  /// <inheritdoc />
  public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Name);

  /// <summary>The name, so that the text of the box is the name.</summary>
  public override string ToString() => Name;
}
