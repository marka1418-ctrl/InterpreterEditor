namespace STNCInterpreter
{
  /// <summary>
  /// An argument of a command register: the address in the program and the register that reads it.
  /// </summary>
  /// <param name="Address">Address in the program (<c>X</c>).</param>
  /// <param name="Register">Name of the register that reads the address while the command is active (<c>X CYCL</c>).</param>
  public sealed record CommandParameterInfo(string Address, string Register);

  /// <summary>
  /// Arguments of a command register.
  /// </summary>
  /// <param name="Register">Name of the command register.</param>
  /// <param name="Parameters">Arguments in the order of the control manual.</param>
  public sealed record CommandRegisterInfo(string Register, CommandParameterInfo[] Parameters);

  /// <summary>
  /// A command the interpreter reads by itself in <c>TransLine</c>, without a register (a cycle <c>CYCLE81(…)</c>, a
  /// macro call <c>G65</c>): listed in <c>ParsedCommands</c> for the configuration editor.
  /// </summary>
  /// <param name="Name">Name as written in the program (<c>CYCLE81</c>, <c>G65</c>).</param>
  /// <param name="Description">What it does.</param>
  public sealed record ParsedCommandInfo(string Name, string Description);

  public partial class NCInterpreter
  {
    /// <summary>
    /// Arguments of the command registers, read by the configuration editor.
    /// </summary>
    /// <remarks>
    /// Keep in step with <see cref="DefineRegister"/>, which routes these addresses to the argument registers while the
    /// command register is active. A register without an entry has no arguments.
    /// </remarks>
    public static IReadOnlyList<CommandRegisterInfo> CommandRegisters { get; } =
    [
      new("DWELL", [new("X", "X DWELL")]),
      new("LCS", [new("X", "X LCS"), new("Y", "Y LCS"), new("Z", "Z LCS")]),
      new("COORDSYS", [new("X", "X CS"), new("Y", "Y CS"), new("Z", "Z CS")]),
      new("INTERP", [new("X", "X"), new("Y", "Y"), new("Z", "Z"), new("A", "A"), new("B", "B"), new("C", "C"),
                     new("I", "XC"), new("J", "YC"), new("K", "ZC"), new("R", "RC"), new("F", "FEED")]),
      new("GPlaneRot", [new("X", "X axes CS"), new("Y", "Y axes CS"), new("Z", "Z axes CS"),
                        new("I", "I Rot CS"), new("J", "J Rot CS"), new("K", "K Rot CS")]),
      new("CYCLE", [new("X", "X CYCL"), new("Y", "Y CYCL"), new("Z", "Z CYCL"), new("R", "R CYCL"), new("Q", "Q CYCL"),
                    new("F", "F CYCL"), new("K", "K CYCL"), new("I", "I CYCL"), new("J", "J CYCL"), new("P", "P CYCL"),
                    new("L", "L CYCL"), new("E", "E CYCL")]),
      new("KORECV", [new("D", "D")]),
      new("KORDL", [new("H", "H")]),
      new("GCSS", [new("S", "SpindleCSS")]),
      new("MSubprogramCall", [new("P", "P Sub"), new("L", "L Sub")]),
      new("MSpRot", [new("S", "Spindle")]),
      new("MChgTool", [new("T", "Tool")]),
      // commands of Interpreter.Fanuc.cs
      new("FanucReference", [.. "XYZABC".Select(a => new CommandParameterInfo(a.ToString(), $"{a} G28"))]),
      new("FanucDataInput", [.. "LPRXYZ".Select(a => new CommandParameterInfo(a.ToString(), $"{a} G10"))]),
      new("FanucAdditionalWCS", [new("P", "P G54.1")]),
      new("FanucRotation", [.. "XYZIJKR".Select(a => new CommandParameterInfo(a.ToString(), $"{a} G68"))]),
    ];
  }
}
