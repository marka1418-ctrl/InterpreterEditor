using System.Globalization;
using InterpreterConfig;

namespace InterpreterEditor;

/// <summary>A choice of the unit of an argument.</summary>
public sealed record UnitChoice(ArgumentUnit Unit, string Title);

/// <summary>Where an argument of a command comes from.</summary>
public enum ArgumentSource
{
  /// <summary>The base interpreter reads it with the command.</summary>
  Interpreter,
  /// <summary>The reference of the control: the command is written with it, the interpreter does not read it.</summary>
  Reference,
  /// <summary>Added by the user.</summary>
  User,
}

/// <summary>An argument of a command in the card.</summary>
public sealed class ArgumentItem : ObservableObject
{
  private readonly Action _changed;
  private ArgumentUnit _unit;
  private string _description;

  /// <summary>Creates the item of an argument.</summary>
  public ArgumentItem(string address, string description, ArgumentUnit unit, ArgumentSource source, Action changed)
  {
    Address = address;
    _description = description;
    _unit = unit;
    Source = source;
    _changed = changed;
    _variableText = DefaultVariableText;
  }

  /// <summary>The variable of the address by the Fanuc rules (R — #18), empty for G L N O P.</summary>
  public string DefaultVariableText =>
    Address.Length == 1 && InterpreterConfig.Fanuc.Macro.MacroCall.FanucVariable(Address[0]) is { } v ? "#" + v.ToString(CultureInfo.InvariantCulture) : "";

  /// <summary>The choices of the unit.</summary>
  public static IReadOnlyList<UnitChoice> UnitChoices { get; } =
  [
    new(ArgumentUnit.Number, "число"),
    new(ArgumentUnit.Seconds, "секунды"),
    new(ArgumentUnit.Milliseconds, "миллисекунды"),
  ];

  /// <summary>The address.</summary>
  public string Address { get; }

  /// <summary>Where the argument comes from.</summary>
  public ArgumentSource Source { get; }

  /// <summary>Whether the argument can be removed: an argument of the interpreter cannot.</summary>
  public bool IsRemovable => Source != ArgumentSource.Interpreter;

  /// <summary>Whether the description is not the user's and cannot be edited.</summary>
  public bool IsDescriptionReadOnly => Source != ArgumentSource.User;

  /// <summary>Where the argument comes from, for the list.</summary>
  public string SourceText => Source switch
  {
    ArgumentSource.Interpreter => "интерпретатор",
    ArgumentSource.Reference => "справочник",
    _ => "добавлен",
  };

  /// <summary>What the argument means.</summary>
  public string Description
  {
    get => _description;
    set { if (Source == ArgumentSource.User && Set(ref _description, value)) _changed(); }
  }

  private bool _isUnused;

  /// <summary>Whether the interpreter reads the argument with its command but the execution does not use its value.</summary>
  public bool IsUnused { get => _isUnused; set => Set(ref _isUnused, value); }

  /// <summary>What the value means.</summary>
  public ArgumentUnit Unit { get => _unit; set { if (Set(ref _unit, value)) _changed(); } }

  private string _variableText = "";
  private bool _required;
  private bool _modal;

  /// <summary>
  /// Takes the settings of a call of a program from the stored argument, without a change. When the setting stores no
  /// variable at all, the variable stays the one of the Fanuc rules.
  /// </summary>
  public ArgumentItem WithCall(CommandArgument stored, bool variablesStored)
  {
    if (variablesStored)
      _variableText = stored.Variable is { } v ? "#" + v.ToString(CultureInfo.InvariantCulture) : "";
    _required = stored.Required;
    _modal = stored.Modal;
    return this;
  }

  /// <summary>The local variable of the called program, as typed: <c>#18</c> or <c>18</c>; empty — not given.</summary>
  public string VariableText
  {
    get => _variableText;
    set
    {
      if (!Set(ref _variableText, value))
        return;
      OnPropertyChanged(nameof(Variable));
      _changed();
    }
  }

  /// <summary>The variable typed, or <c>null</c> when none or not a number (<see cref="IsVariableInvalid"/>).</summary>
  public int? Variable =>
    int.TryParse(_variableText.Trim().TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out int v) ? v : null;

  /// <summary>Something is typed in the variable, but it is not a number.</summary>
  public bool IsVariableInvalid => _variableText.Trim().Length > 0 && Variable == null;

  /// <summary>The settings of the call differ from the Fanuc rules: another variable, required or remembered.</summary>
  public bool IsCallChanged =>
    _required || _modal || (Variable is { } v ? "#" + v.ToString(CultureInfo.InvariantCulture) : _variableText.Trim()) != DefaultVariableText;

  /// <summary>A call without the address is an alarm.</summary>
  public bool Required { get => _required; set { if (Set(ref _required, value)) _changed(); } }

  /// <summary>The value is remembered for the next points of the cycle, to G80.</summary>
  public bool Modal { get => _modal; set { if (Set(ref _modal, value)) _changed(); } }

  /// <summary>
  /// Makes the argument to store; the settings of a call only for the call of a program (remembered values only for
  /// a cycle), so that a setting chosen and then left by another execution is not stored.
  /// </summary>
  public CommandArgument ToArgument(bool call = false, bool cycle = false) => new()
  {
    Address = Address,
    Unit = _unit,
    Description = Source == ArgumentSource.User ? _description.Trim() : "",
    Variable = call ? Variable : null,
    Required = call && _required,
    Modal = call && cycle && _modal,
  };
}
