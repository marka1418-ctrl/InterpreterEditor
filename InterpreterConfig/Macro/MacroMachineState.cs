#nullable enable
using System.Globalization;

namespace InterpreterConfig.Macro;

/// <summary>A word of a block after its variables are computed: <c>X12.5</c>, <c>G90</c>.</summary>
/// <param name="Address">The letter: <c>X</c>; a word with a comma keeps it: <c>,C</c>.</param>
/// <param name="Text">The word as it goes to the kernel.</param>
/// <param name="Value">Its value; <c>null</c> for an address without one.</param>
/// <param name="Literal">Written as a number in the program, not computed: <c>X10</c> without a point is 0.01 mm.</param>
/// <param name="HasPoint">The number has a decimal point.</param>
internal readonly record struct MacroWord(string Address, string Text, double? Value, bool Literal, bool HasPoint)
{
  /// <summary>Addresses whose number without a point is in least increments (0.001 mm, 0.001°).</summary>
  private const string IncrementAddresses = "XYZUVWABCIJKRQ";

  public bool Is(char address, double value) => Address.Length == 1 && Address[0] == address && Value == value;

  /// <summary>The value in mm, degrees or as is: a literal <c>X10</c> is 0.01, a computed <c>X#1</c> is #1.</summary>
  public double Measure =>
    Literal && !HasPoint && Address.Length == 1 && IncrementAddresses.Contains(Address[0]) ? (Value ?? 0) / 1000 : Value ?? 0;
}

/// <summary>
/// What the program can read of the state of the control: the modal G codes (<c>#4001…#4030</c>), the last F S T H D M
/// (<c>#4109</c>, <c>#4119</c> …), the end point of the last block (<c>#5001…#5003</c>), and every other system
/// variable once it is written. Kept from the blocks the macro program gives the kernel.
/// </summary>
internal sealed class MacroMachineState(Action<string> warn)
{
  /// <summary>The state at power on: G00 G17 G90 G94 G21 G40 G49 G80 G98 G50 G67 G97 G54 G64 G69.</summary>
  private static readonly Dictionary<int, double> PowerOn = new()
  {
    [1] = 0, [2] = 17, [3] = 90, [5] = 94, [6] = 21, [7] = 40, [8] = 49, [9] = 80, [10] = 98, [11] = 50,
    [12] = 67, [13] = 97, [14] = 54, [15] = 64, [16] = 69,
  };

  private readonly Dictionary<int, double> _groups = new(PowerOn);
  private readonly Dictionary<int, double?> _written = [];
  private readonly double[] _position = new double[3];
  private readonly HashSet<int> _warned = [];

  public double? Get(int number)
  {
    if (number is > 4000 and <= 4030)
      return _groups.TryGetValue(number - 4000, out double g) ? g : null;
    if (number is >= 5001 and <= 5003)
      return _position[number - 5001];
    if (number is >= 5021 and <= 5023 or >= 5041 and <= 5043)
    {
      Warn(number, $"#{number}: положение станка взято как конечная точка последнего кадра (#5001…#5003).");
      return _position[(number - 1) % 20 % 3];
    }
    if (number == 3011)
      return double.Parse(DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    if (number == 3012)
      return double.Parse(DateTime.Now.ToString("HHmmss", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    if (_written.TryGetValue(number, out double? value))
      return value;
    if (number is 3001 or 3002 or 3003 or 3004 or 3005 or 3901 or 3902)
      return 0;
    if (number is > 4100 and < 4200)
      return null; // F S T … not programmed yet: vacant, as #9=#4109 expects
    Warn(number, $"#{number}: значение на станке неизвестно симуляции, взят 0.");
    return 0;
  }

  public void Set(int number, double? value)
  {
    if (number is >= 4000 and < 5000 or >= 5001 and <= 5099)
      throw new MacroLineException($"#{number} только для чтения.");
    _written[number] = value;
  }

  /// <summary>The cycle a program does (<c>#4009</c> = 81), or 80 when it ends: its Z moves are moves of the tool.</summary>
  public void SetCycle(double code)
  {
    _groups[9] = code;
    _cycleByProgram = code != 80;
  }

  private bool _cycleByProgram;

  /// <summary>Takes the modal state from a block that goes to the kernel.</summary>
  public void Apply(IReadOnlyList<MacroWord> words)
  {
    bool noMove = false;
    foreach (MacroWord word in words)
    {
      if (word.Value is not { } value || word.Address.Length != 1)
        continue;
      switch (word.Address[0])
      {
        case 'G':
          if (value is 53 or 28 or 30 or 92 or 52 or 10)
            noMove = true; // machine coordinates, reference point, coordinate setting: not an end point in the work system
          int group = FanucCodes.GroupOf("G" + value.ToString(CultureInfo.InvariantCulture));
          if (group != FanucCodes.NoGroup && group > 0)
            _groups[group] = value;
          break;
        case 'B': _written[4102] = value; break;
        case 'D': _written[4107] = value; break;
        case 'E': _written[4108] = value; break;
        case 'F': _written[4109] = value; break;
        case 'H': _written[4111] = value; break;
        case 'M': _written[4113] = value; break;
        case 'N': _written[4114] = value; break;
        case 'S': _written[4119] = value; break;
        case 'T': _written[4120] = value; break;
      }
    }
    if (noMove)
      return;

    bool incremental = _groups.GetValueOrDefault(3) == 91;
    bool cycle = !_cycleByProgram && _groups.GetValueOrDefault(9, 80) != 80;
    foreach (MacroWord word in words)
    {
      int axis = word.Address switch { "X" => 0, "Y" => 1, "Z" => 2, _ => -1 };
      if (axis < 0 || word.Value == null || (cycle && axis == 2))
        continue; // Z of a cycle is the bottom of the hole, not where the tool stays
      _position[axis] = incremental ? _position[axis] + word.Measure : word.Measure;
    }
  }

  private void Warn(int number, string message)
  {
    if (_warned.Add(number))
      warn(message);
  }
}
