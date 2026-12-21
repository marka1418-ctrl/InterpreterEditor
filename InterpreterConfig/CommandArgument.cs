using System.Globalization;

namespace InterpreterConfig;

/// <summary>
/// What the value of an argument means. The names are written to the configuration file and must never change.
/// </summary>
public enum ArgumentUnit
{
  /// <summary>A number without a unit.</summary>
  Number,
  /// <summary>Time in seconds (<c>G4 X1.5</c>).</summary>
  Seconds,
  /// <summary>Time in milliseconds, an integer (<c>G4 P1500</c>).</summary>
  Milliseconds,
}

/// <summary>An argument of a command: an address read with it in the block (<c>P</c> of <c>G4 P1500</c>).</summary>
public sealed class CommandArgument
{
  /// <summary>The address, one upper-case letter.</summary>
  public required string Address { get; init; }

  /// <summary>What the value means.</summary>
  public ArgumentUnit Unit { get; set; } = ArgumentUnit.Number;

  /// <summary>Description of an argument the user added; empty for an argument of the interpreter.</summary>
  public string Description { get; set; } = "";

  /// <summary>
  /// For <see cref="ExecutionMode.CallProgram"/>: the local variable of the called program the value goes to
  /// (<c>#18</c> for R); <c>null</c> — not given to the program. When no argument of the command has one, every word
  /// of the block goes to the variable of the Fanuc rules (X #24, R #18 …).
  /// </summary>
  public int? Variable { get; set; }

  /// <summary>For <see cref="ExecutionMode.CallProgram"/>: a call without this address (in the block or remembered) is an alarm.</summary>
  public bool Required { get; set; }

  /// <summary>For a call as a cycle: the value is remembered for the next points of the cycle, to G80.</summary>
  public bool Modal { get; set; }

  /// <summary>The local variables a call can give a value: #1…#33.</summary>
  public static bool IsValidVariable(int variable) => variable is >= 1 and <= 33;

  /// <summary>Whether the unit is a time, so that a dwell can take its time from the argument.</summary>
  public bool IsTime => Unit is ArgumentUnit.Seconds or ArgumentUnit.Milliseconds;

  /// <summary>Whether an address can be an argument: one upper-case Latin letter other than G, M, N and O.</summary>
  public static bool IsValidAddress(string address) =>
    address.Length == 1 && address[0] is >= 'A' and <= 'Z' && address is not ("G" or "M" or "N" or "O");

  /// <summary>
  /// Converts the value of a time argument as written in the block to seconds, by the rules of the Fanuc controls:
  /// seconds with a point are seconds, without a point thousandths (<c>X1000</c> is 1 s); milliseconds are an
  /// integer (<c>P1500</c> is 1.5 s), a point in them is an error of the program.
  /// </summary>
  /// <param name="unit">Unit of the argument.</param>
  /// <param name="text">The value as written (<c>1.5</c>, <c>1500</c>).</param>
  /// <param name="pointNotAllowed">Set when a millisecond value has a point.</param>
  /// <returns>Seconds, or <c>null</c> when the text is not a number or the unit is not a time.</returns>
  public static double? ToSeconds(ArgumentUnit unit, string text, out bool pointNotAllowed)
  {
    text = text.Trim();
    bool hasPoint = text.Contains('.');
    pointNotAllowed = unit == ArgumentUnit.Milliseconds && hasPoint;
    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
      return null;

    return unit switch
    {
      ArgumentUnit.Seconds => hasPoint ? value : value / 1000.0,
      ArgumentUnit.Milliseconds => value / 1000.0,
      _ => null,
    };
  }
}

/// <summary>Names of the argument units in the configuration file.</summary>
public static class ArgumentUnitNames
{
  /// <summary>Returns the file name of a unit.</summary>
  public static string ToFileName(ArgumentUnit unit) => unit.ToString();

  /// <summary>Reads a unit from its file name; an unknown name is an error, not a silent default.</summary>
  public static ArgumentUnit Parse(string name) =>
    Enum.TryParse(name, ignoreCase: false, out ArgumentUnit unit) && Enum.IsDefined(unit)
      ? unit
      : throw new FormatException($"Unknown argument unit \"{name}\".");
}
