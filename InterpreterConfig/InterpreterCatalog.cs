namespace InterpreterConfig;

/// <summary>Kind of a command in the command list.</summary>
public enum CommandKind
{
  /// <summary>Preparatory function (G).</summary>
  G,
  /// <summary>Miscellaneous function (M).</summary>
  M,
  /// <summary>Address read on its own: axis, feed, spindle speed, tool.</summary>
  Address,
}

/// <summary>An argument of a command.</summary>
/// <param name="Address">Address in the program.</param>
/// <param name="Description">What the interpreter reads it as.</param>
public sealed record CommandParameter(string Address, string Description);

/// <summary>
/// A command of the base interpreter, one per code: the register <c>INTERP</c> with G0..G3 gives four commands.
/// </summary>
public sealed class CatalogCommand
{
  /// <summary>Normalized name (<c>G43.4</c>, <c>M8</c>, <c>X</c>).</summary>
  public required string Code { get; init; }

  /// <summary>Kind of the command.</summary>
  public required CommandKind Kind { get; init; }

  /// <summary>Name of the register of the base interpreter that reads the command.</summary>
  public required string Register { get; init; }

  /// <summary>Comment of the register.</summary>
  public required string Comment { get; init; }

  /// <summary>Name of the handler of the base interpreter; empty when the register has none.</summary>
  public required string Handler { get; init; }

  /// <summary>Whether the register keeps its value from block to block.</summary>
  public required bool Modal { get; init; }

  /// <summary>Arguments of the command.</summary>
  public required IReadOnlyList<CommandParameter> Parameters { get; init; }
}

/// <summary>
/// The commands of a base interpreter, read from its DLL.
/// </summary>
public sealed class InterpreterCatalog
{
  /// <summary>Path of the <c>.snci</c> file.</summary>
  public required string SnciPath { get; init; }

  /// <summary>Description from the <c>.snci</c> file.</summary>
  public required string Description { get; init; }

  /// <summary>Commands in program order.</summary>
  public required IReadOnlyList<CatalogCommand> Commands { get; init; }

  /// <summary>Methods a command can call (<see cref="ExecutionMode.CallMethod"/>): name and description.</summary>
  public required IReadOnlyList<CommandParameter> Methods { get; init; }

  /// <summary>Problems found while reading: an argument register that does not exist, a code read twice.</summary>
  public required IReadOnlyList<string> Warnings { get; init; }
}
