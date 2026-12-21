namespace STNCInterpreter
{
  /// <summary>
  /// Main class providing an interface for working with the machine control program interpreter.
  /// </summary>
  /// <remarks>
  /// Implements marshaling mechanism for remote interaction
  /// </remarks>
  public class Interpreter : MarshalByRefObject
  {
    /// <summary>
    /// Creates a new instance of the interpreter.
    /// </summary>
    /// <returns>Object implementing <see cref="INCT_Interpreter"/>.</returns>
    public static INCT_Interpreter NCT_GetInterface() => new NCInterpreter();

    /// <summary>
    /// Frees memory by invoking the garbage collector and waiting for finalizers to complete.
    /// Automatically called when the interpreter finishes its work.
    /// </summary>
    public static void NCT_FreeMemory()
    {
      // GC.MaxGeneration - ensures collection of all object generations (0, 1, and 2), not just the youngest generation, providing more complete memory cleanup.
      // GCCollectionMode.Aggressive - forces immediate collection
      // blocking: true - makes the call blocking, which means the method won't return control until garbage collection is complete.
      // compacting: true - enables memory compaction, including for Large Object Heap (LOH), which helps reduce memory fragmentation.
      GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
      GC.WaitForPendingFinalizers();
    }
  }

  /// <summary>
  /// Partial implementation of the machine control program interpreter.
  /// Inherits from the <see cref="AbstractInterpreter"/> base class and implements the <see cref="INCT_Interpreter"/> interface.
  /// </summary>
  public partial class NCInterpreter : AbstractInterpreter, INCT_Interpreter
  {

    /// <summary>
    /// Returns the unique identifier of the interpreter library.
    /// This identifier is used in the CAM system to identify the library.
    /// </summary>
    /// <returns>String containing the GUID identifier.</returns>
    public override string GetIdentifier() => "{C02A87DE-9DB3-4B70-8755-53C3CCCF0907}"; 
  }
}
