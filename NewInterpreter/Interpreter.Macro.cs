using System.Runtime.InteropServices;
using InterpreterConfig;
using InterpreterConfig.Fanuc.Macro;

namespace STNCInterpreter
{
  /// <summary>
  /// The Fanuc macro language: an NC program with variables, jumps, loops or calls of programs (<c>M98</c>,
  /// <c>G65</c>, a code configured to call a program) is executed by <see cref="MacroRunner"/>, which gives the kernel
  /// the NC blocks with the values of the variables. The programs of the machine are read from the folder
  /// <c>Programs</c> next to the DLL, as the control punches them. A program without any of that is read by the kernel
  /// as before.
  /// <para>
  /// The kernel still reads the NC program line by line: every line is taken here, and the blocks the runner gives for it
  /// (<see cref="MacroLineFeed"/>, with the blocks of the programs it calls) are run at that line by
  /// <c>Kernel.DoSubprogram</c>. So the simulation shows the line being executed and the messages stand at their lines.
  /// </para>
  /// </summary>
  public partial class NCInterpreter
  {
    private enum MacroState { NotChecked, Off, Lines, Starting, Running, Done }

    /// <summary>
    /// Commands this interpreter reads by itself, without a register: the macro calls the macro runner executes. Read by
    /// the configuration editor, which shows them as read by the interpreter.
    /// </summary>
    public static IReadOnlyList<ParsedCommandInfo> ParsedCommands { get; } =
    [
      new("G65", "Вызов макропрограммы"),
      new("G66", "Модальный вызов макропрограммы"),
      new("G67", "Отмена модального вызова макропрограммы"),
    ];

    /// <summary>Queued command: the kernel starts reading the blocks of the macro runner.</summary>
    private const nint MacroStartCommand = 1002;
    /// <summary>Queued command: an alarm of the control.</summary>
    private const nint MacroAlarmCommand = 1003;
    /// <summary>Queued command: a stop with a message (<c>#3006</c>).</summary>
    private const nint MacroMessageStopCommand = 1004;

    private MacroState _macroState;
    private MacroRunner _macroRunner;
    /// <summary>The blocks of the runner shared out by the lines of the NC program.</summary>
    private MacroLineFeed _macroFeed;
    /// <summary>The blocks of the line being executed.</summary>
    private MacroBlockReader _macroReader;
    /// <summary>The blocks of the lines read and not run yet, in their order (the kernel may read a line ahead).</summary>
    private readonly Queue<MacroBlockReader> _pendingReaders = new();
    /// <summary>The blocks of the line read last.</summary>
    private MacroBlockReader _lastReader;
    private MacroLibrary _machinePrograms;
    private int _reportedMacroWarnings;
    /// <summary>An alarm stopped the program: nothing more is read to the end of the calculation.</summary>
    private bool _macroAlarm;

    partial void NextOperationCustom()
    {
      if (_macroAlarm)
        return;
      _macroState = MacroState.NotChecked;
      _macroRunner = null;
      _macroFeed = null;
      _macroReader = null;
      _pendingReaders.Clear();
      _lastReader = null;
      _reportedMacroWarnings = 0;
    }

    partial void TransLineCustom(string currentLine, ref int processedChars, ref bool handled)
    {
      if (_macroAlarm)
      {
        processedChars = currentLine?.Length ?? 0;
        handled = true;
        return;
      }

      switch (_macroState)
      {
        case MacroState.NotChecked:
          if (MacroBlockReader.IsSignal(currentLine))
          {
            // a signal line of the previous calculation: the kernel had read it ahead when the program ended (M30)
            // and gives it again as the first line of this one; it is not a block of the program
            processedChars = currentLine.Length;
            handled = true;
            return;
          }
          _macroState = MacroState.Off;
          if (StartMacroRunner(currentLine ?? ""))
          {
            _macroState = MacroState.Lines;
            ExecuteMainLine(currentLine, ref processedChars, ref handled);
          }
          break;

        case MacroState.Lines:
        case MacroState.Starting: // a line read ahead, before the blocks of the line before it are run
          ExecuteMainLine(currentLine, ref processedChars, ref handled);
          break;

        case MacroState.Running:
          ReportMacroWarnings();
          nint signal = currentLine switch
          {
            MacroBlockReader.EndLine => -1,
            MacroBlockReader.AlarmLine => MacroAlarmCommand,
            MacroBlockReader.MessageLine => MacroMessageStopCommand,
            _ => 0,
          };
          if (signal == 0)
            return; // a block of the program: the kernel reads it
          processedChars = currentLine.Length;
          handled = true;
          if (signal > 0)
            Commands.Add(signal);
          else
            _macroState = _pendingReaders.Count > 0 ? MacroState.Starting
              : _macroFeed?.Ended == false ? MacroState.Lines : MacroState.Done;
          break;

        case MacroState.Done:
          // the rest of the NC program as the kernel has it: already executed by the macro runner
          processedChars = currentLine?.Length ?? 0;
          handled = true;
          break;
      }
    }

    /// <summary>
    /// A line of the NC program as the kernel reads it: taken whole; the blocks the runner gives for it are run at it.
    /// </summary>
    private void ExecuteMainLine(string currentLine, ref int processedChars, ref bool handled)
    {
      processedChars = currentLine?.Length ?? 0;
      handled = true;
      if (_macroFeed == null || _macroFeed.Ended)
      {
        if (_pendingReaders.Count == 0)
          _macroState = MacroState.Done;
        return;
      }

      // the blocks of the line before are computed first: they are not the blocks of this one
      _lastReader?.Drain();
      MacroLineBlocks blocks = _macroFeed.Line(currentLine);
      ReportMacroWarnings();
      if (blocks == null)
        return; // a jump over this line, an assignment, a label, a line of the number of the program
      _lastReader = new MacroBlockReader(blocks, () => _macroRunner.ProgramEnded);
      _pendingReaders.Enqueue(_lastReader);
      Commands.Add(MacroStartCommand);
      _macroState = MacroState.Starting;
    }

    /// <summary>Executes a queued command of the macro runner; <c>false</c> for another command.</summary>
    private bool ExecuteMacroCommand(nint command)
    {
      switch (command)
      {
        case MacroStartCommand:
          if (!_pendingReaders.TryDequeue(out _macroReader))
            return true;
          _macroState = MacroState.Running;
          Kernel.DoSubprogram(_macroReader, 1);
          return true;

        case MacroAlarmCommand:
          string alarm = _macroReader?.Alarm ?? "тревога макропрограммы.";
          (CLD as INCT_CLData_Comment)?.AddComment("ALARM: " + alarm);
          CLD.AddStop();
          Notify("Тревога стойки, программа остановлена. " + alarm, TNCMessageType.nmtError);
          _macroAlarm = true;
          _isEndOfProgram = true;
          return true;

        case MacroMessageStopCommand:
          string message = _macroReader?.Message ?? "";
          (CLD as INCT_CLData_Comment)?.AddComment("STOP: " + message);
          CLD.AddStop();
          Notify("Останов с сообщением (#3006): " + message, TNCMessageType.nmtWarning);
          return true;

        default:
          return false;
      }
    }

    /// <summary>Starts the macro runner when the NC program needs it; <c>false</c> leaves the program to the kernel.</summary>
    private bool StartMacroRunner(string currentLine)
    {
      if (Kernel?.ProgramManager is not INCT_ProgramManager2 programs)
        return false;

      var callCodes = new Dictionary<string, MacroCall>(StringComparer.Ordinal);
      foreach (CommandSetting setting in _configuration?.Settings.Where(s => s.Mode == ExecutionMode.CallProgram) ?? [])
        callCodes[setting.Code] = MacroCall.From(setting);

      if (FindProgramText(programs, currentLine) is not { } text)
        return false;
      MacroLibrary original = MacroLibrary.FromText(text);
      MacroLibrary nc = original;
      if (_preprocess != null)
      {
        // the preprocessing of blocks changes the lines: the program is read by the macro runner, which gives the kernel
        // the changed lines; the line of a program number is not changed, so the lines stay where they were
        nc = MacroLibrary.FromText(text, preprocess: PreprocessLine);
        _machinePrograms ??= LoadMachinePrograms();
        if (nc.PreprocessedLines > 0)
          Log($"Preprocess: {nc.PreprocessedLines} line(s) of the NC program changed.", TNCMessageType.nmtInfo);
      }
      bool preprocessed = nc.PreprocessedLines > 0 || _machinePrograms?.PreprocessedLines > 0;
      if (!preprocessed && !MacroRunner.IsNeeded(nc, callCodes.Keys))
        return false;

      _machinePrograms ??= LoadMachinePrograms();
      var words = _configuration?.Settings.Select(s => s.Code).Where(CommandCode.IsWord).ToList() ?? [];
      _macroRunner = new MacroRunner(nc, _machinePrograms, callCodes) { CommandWords = words, MarkLines = true };
      int start = StartLineOf(original.First, currentLine);
      _macroFeed = new MacroLineFeed(_macroRunner, original.First, start);
      Log($"Macro: the NC program is executed by the macro runner from line {start + 1}; " +
          $"{_machinePrograms.Programs.Count} program(s) of the machine, {callCodes.Count} code(s) call a program.", TNCMessageType.nmtInfo);
      return true;
    }

    /// <summary>The text of the part of the NC program the kernel reads, found by its first line.</summary>
    private static string FindProgramText(INCT_ProgramManager2 programs, string currentLine)
    {
      string key = LineKey(currentLine);
      for (int i = 0; i < programs.Count; i++)
      {
        if (programs.GetPartByIndex(i) is not { } part)
          continue;
        var lines = new List<string>();
        while (!part.EndOfFile() && lines.Count < 10_000_000)
          lines.Add(part.GetNextLine() ?? "");
        if (key.Length == 0 || lines.Any(l => LineKey(l) == key))
          return string.Join("\n", lines);
      }
      return null;
    }

    /// <summary>The line of the main program the kernel starts at; 0 for its number or a <c>%</c>.</summary>
    private static int StartLineOf(MacroProgram main, string currentLine)
    {
      string key = LineKey(currentLine);
      for (int i = 0; main != null && i < main.Lines.Count; i++)
        if (LineKey(main.Lines[i]) == key)
          return i;
      return 0;
    }

    /// <summary>A line without comments and spaces, in upper case, to compare lines.</summary>
    private static string LineKey(string line) => MacroLineFeed.Key(line);

    private MacroLibrary LoadMachinePrograms()
    {
      string location = typeof(NCInterpreter).Assembly.Location;
      if (string.IsNullOrEmpty(location))
        return MacroLibrary.Empty;
      string folder = MacroLibrary.FolderFor(location);
      MacroLibrary library = MacroLibrary.Load(folder, _preprocess != null ? PreprocessLine : null);
      Log($"Programs of the machine: {folder}, {library.Programs.Count} program(s)" +
          (library.PreprocessedLines > 0 ? $", {library.PreprocessedLines} line(s) changed by the preprocessing." : "."), TNCMessageType.nmtInfo);
      foreach (string problem in library.Problems)
        Notify($"Программы станка: {problem}", TNCMessageType.nmtWarning);
      return library;
    }

    /// <summary>The preprocessing of blocks of the configuration, or <c>null</c>.</summary>
    private CommandLogic _preprocess;
    /// <summary>The messages of the preprocessing already shown: a message of every block is shown once.</summary>
    private readonly HashSet<string> _preprocessMessages = new(StringComparer.Ordinal);

    /// <summary>A block changed by the preprocessing of blocks.</summary>
    private string PreprocessLine(string line) => _preprocess.Preprocess(line, new PreprocessHost(this));

    /// <summary>The messages of the preprocessing of blocks; it has no other actions (checked when the file was read).</summary>
    private sealed class PreprocessHost(NCInterpreter interpreter) : ILogicHost
    {
      public void Dwell(double seconds) { }

      public void CallMethod(string name) { }

      public void Origin(double number) { }

      public void Warning(string text) => Show(text, TNCMessageType.nmtWarning);

      public void Error(string text) => Show(text, TNCMessageType.nmtError);

      private void Show(string text, TNCMessageType type)
      {
        if (interpreter._preprocessMessages.Add(text))
          interpreter.Notify($"Предобработка кадров: {text}", type);
      }
    }

    private void ReportMacroWarnings()
    {
      if (_macroRunner == null)
        return;
      IReadOnlyList<string> warnings = _macroRunner.Warnings;
      for (; _reportedMacroWarnings < warnings.Count; _reportedMacroWarnings++)
        Notify(warnings[_reportedMacroWarnings], TNCMessageType.nmtWarning);
    }
  }

  /// <summary>
  /// The blocks of one line of the NC program as a program text for <see cref="INCT_Kernel2.DoSubprogram"/>. A block is
  /// computed when the kernel asks for it. The last line is <see cref="EndLine"/>; an alarm and a stop with a message are
  /// lines the interpreter turns into commands.
  /// </summary>
  [ComVisible(true)]
  [ClassInterface(ClassInterfaceType.None)]
  public sealed class MacroBlockReader : INCT_Program
  {
    public const string EndLine = "MACRO-END";
    public const string AlarmLine = "MACRO-ALARM";
    public const string MessageLine = "MACRO-MESSAGE";

    /// <summary>Whether a line is a signal line of the reader, not a block of the program.</summary>
    public static bool IsSignal(string line) => line?.Trim() is EndLine or AlarmLine or MessageLine;

    private readonly MacroLineBlocks _blocks;
    private readonly Func<bool> _programEnded;
    private readonly Queue<string> _lines = new();
    private bool _finished;

    /// <param name="blocks">The blocks of the line.</param>
    /// <param name="programEnded">Whether the program ended with M30/M2: the kernel stops there by itself.</param>
    internal MacroBlockReader(MacroLineBlocks blocks, Func<bool> programEnded)
    {
      _blocks = blocks;
      _programEnded = programEnded;
    }

    /// <summary>The alarm the program stopped with, or <c>null</c>.</summary>
    public string Alarm => _blocks.Alarm;

    /// <summary>The message of the last stop with a message.</summary>
    public string Message { get; private set; }

    public bool EndOfFile()
    {
      Fill();
      return _lines.Count == 0;
    }

    public string GetNextLine()
    {
      Fill();
      return _lines.Count > 0 ? _lines.Dequeue() : "";
    }

    /// <summary>Computes the rest of the blocks now: the blocks of the next line are computed after them.</summary>
    internal void Drain()
    {
      while (!_finished)
        Read();
    }

    private void Fill()
    {
      if (_lines.Count == 0 && !_finished)
        Read();
    }

    private void Read()
    {
      if (_blocks.Next() is not { } block)
      {
        _finished = true;
        if (_blocks.Alarm != null)
        {
          _lines.Enqueue(AlarmLine);
          _lines.Enqueue(EndLine);
        }
        // after M30 the kernel stops by itself; a line after it would be read ahead and left to the next calculation
        else if (!_programEnded())
          _lines.Enqueue(EndLine);
        return;
      }
      if (block.Kind == MacroBlockKind.MessageStop)
      {
        Message = block.Text;
        _lines.Enqueue(MessageLine);
      }
      else
        _lines.Enqueue(block.Text);
    }
  }
}
