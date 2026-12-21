namespace InterpreterConfig;

/// <summary>
/// How a command is executed. The names are written to the configuration file and must never change.
/// </summary>
public enum ExecutionMode
{
  /// <summary>The handler of the base interpreter.</summary>
  Standard,
  /// <summary>The command is read and has no effect.</summary>
  DoNothing,
  /// <summary>A dwell of a fixed time.</summary>
  Wait,
  /// <summary>A subprogram file is executed in place of the command.</summary>
  CallProgram,
  /// <summary>A named method of the interpreter is executed in place of the command.</summary>
  CallMethod,
  /// <summary>The logic written by the user in a text file (<see cref="CommandLogic"/>) is executed in place of the command.</summary>
  Logic,
  /// <summary>The command is executed as another command of the interpreter (<c>G83.1</c> as <c>G73</c>).</summary>
  Alias,
}

/// <summary>
/// Names of the execution modes in the configuration file.
/// </summary>
public static class ExecutionModeNames
{
  /// <summary>Returns the file name of a mode.</summary>
  public static string ToFileName(ExecutionMode mode) => mode.ToString();

  /// <summary>Reads a mode from its file name; an unknown name is an error, not a silent default.</summary>
  public static ExecutionMode Parse(string name) =>
    Enum.TryParse(name, ignoreCase: false, out ExecutionMode mode) && Enum.IsDefined(mode)
      ? mode
      : throw new FormatException($"Unknown execution mode \"{name}\".");
}
