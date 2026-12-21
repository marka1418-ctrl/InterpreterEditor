#nullable enable
namespace InterpreterConfig.Fanuc.Macro;

/// <summary>An address of a call of a program and what is done with its value.</summary>
/// <param name="Address">The letter: <c>R</c>.</param>
/// <param name="Variable">The local variable of the called program it goes to (<c>18</c>); <c>null</c> — not given.</param>
/// <param name="Required">Without it (in the block or remembered) the call is an alarm.</param>
/// <param name="Modal">Remembered for the next points of the cycle, to G80.</param>
public sealed record MacroCallArgument(char Address, int? Variable = null, bool Required = false, bool Modal = false);

/// <summary>
/// A code that calls a program (<c>G81</c> → <c>O9081</c>): once, in its block, or as a cycle — at the point of its block
/// and of every next block with a point, to G80 or G00…G03.
/// </summary>
public sealed class MacroCall
{
  public MacroCall(string program, bool cycle = false, IEnumerable<MacroCallArgument>? arguments = null)
  {
    Program = program;
    Cycle = cycle;
    Arguments = arguments?.ToList() ?? [];
  }

  /// <summary>The program called: <c>O9081</c>.</summary>
  public string Program { get; }

  /// <summary>Called as a cycle, at every point to G80.</summary>
  public bool Cycle { get; }

  /// <summary>The addresses with settings; empty — every word of the block by the Fanuc rules.</summary>
  public IReadOnlyList<MacroCallArgument> Arguments { get; }

  /// <summary>Each value goes to the variable set for its address; otherwise by the Fanuc rules (X #24, R #18 …).</summary>
  public bool IsExplicit => Arguments.Any(a => a.Variable != null);

  /// <summary>The setting of an address, or <c>null</c>.</summary>
  public MacroCallArgument? Find(string address) =>
    address.Length == 1 ? Arguments.FirstOrDefault(a => a.Address == address[0]) : null;

  /// <summary>
  /// The variable of an address by the Fanuc rules of <c>G65</c> (argument specification I): A #1, B #2, C #3, I #4,
  /// J #5, K #6, D #7, E #8, F #9, H #11, M #13, Q #17, R #18, S #19, T #20, U #21, V #22, W #23, X #24, Y #25, Z #26;
  /// <c>null</c> for an address that is not given (G L N O P).
  /// </summary>
  public static int? FanucVariable(char address) => address switch
  {
    'A' => 1, 'B' => 2, 'C' => 3, 'I' => 4, 'J' => 5, 'K' => 6, 'D' => 7, 'E' => 8, 'F' => 9, 'H' => 11, 'M' => 13,
    'Q' => 17, 'R' => 18, 'S' => 19, 'T' => 20, 'U' => 21, 'V' => 22, 'W' => 23, 'X' => 24, 'Y' => 25, 'Z' => 26,
    _ => null,
  };

  /// <summary>The call of a command of the configuration with <see cref="ExecutionMode.CallProgram"/>.</summary>
  public static MacroCall From(CommandSetting setting) => new(
    setting.Program,
    setting.CallAsCycle,
    setting.Arguments
      .Where(a => a.Address.Length == 1)
      .Select(a => new MacroCallArgument(a.Address[0], a.Variable, a.Required, a.Modal)));
}
