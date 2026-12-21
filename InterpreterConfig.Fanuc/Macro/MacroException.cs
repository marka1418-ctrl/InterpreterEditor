#nullable enable
namespace InterpreterConfig.Fanuc.Macro;

/// <summary>
/// An error the control stops the program at with an alarm: an undefined label, division by zero, a subprogram that
/// does not exist, <c>#3000</c>.
/// </summary>
public sealed class MacroException(string program, int line, string message) : Exception(message)
{
  /// <summary>Name of the program: <c>O9010</c>, <c>ToolChange</c>, or empty for the main program.</summary>
  public string Program { get; } = program;

  /// <summary>Number of the line in its file, from 1; 0 when the error is not tied to a line.</summary>
  public int Line { get; } = line;

  /// <summary>The message for the machine user: where and what.</summary>
  public string Text => Line > 0 ? $"{Where}, строка {Line}: {Message}" : $"{Where}: {Message}";

  private string Where => string.IsNullOrEmpty(Program) ? "УП" : Program;
}

/// <summary>An error of a line; the runner adds the program and the line.</summary>
internal sealed class MacroLineException(string message) : Exception(message);
