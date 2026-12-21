namespace STNCInterpreter
{
  /// <summary>
  /// Extension points of the interpreter. Implement a method in your own file, for example:
  /// <code>
  /// public partial class NCInterpreter
  /// {
  ///   partial void AddCustomRegisters() { ... }
  /// }
  /// </code>
  /// A method without an implementation is removed by the compiler and changes nothing.
  /// </summary>
  public partial class NCInterpreter
  {
    /// <summary>Called at the end of <see cref="Initialize"/>.</summary>
    partial void InitializeCustom();

    /// <summary>Called at the end of <see cref="CreateRegisters"/>: add registers and arguments here.</summary>
    partial void AddCustomRegisters();

    /// <summary>
    /// Called first in <see cref="DefineRegister"/> for an upper-case address; set <paramref name="index"/>
    /// to a register index to take the address, leave it at -1 to keep the standard choice.
    /// </summary>
    partial void DefineCustomRegister(string address, ref int index);

    /// <summary>
    /// Called first in <see cref="TransLine"/>; set <paramref name="handled"/> to read the line yourself, with the
    /// characters read in <paramref name="processedChars"/>.
    /// </summary>
    partial void TransLineCustom(string currentLine, ref int processedChars, ref bool handled);

    /// <summary>Called at the end of <see cref="BeforeInterprete"/>, at the start of every block.</summary>
    partial void BeforeInterpreteCustom();

    /// <summary>Called in <see cref="NextOperation"/>, before each part of the program.</summary>
    partial void NextOperationCustom();

    /// <summary>Called for command types that the standard dispatch does not know.</summary>
    partial void ExecuteCustomCommand(IntPtr execParam);

    /// <summary>Called before the spindle command (on, off, orient) is output.</summary>
    partial void BeforeSpindleCommand();

    /// <summary>Called before the tool is loaded: approach, retract or a tool change position.</summary>
    partial void BeforeToolChange(int toolNumber);

    /// <summary>Called after the tool is loaded.</summary>
    partial void AfterToolChange(int toolNumber);
  }
}
