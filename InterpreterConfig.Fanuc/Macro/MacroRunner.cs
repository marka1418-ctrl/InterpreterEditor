#nullable enable
using System.Globalization;
using System.Text;

namespace InterpreterConfig.Fanuc.Macro;

/// <summary>What a block given to the kernel is.</summary>
public enum MacroBlockKind
{
  /// <summary>An NC block for the kernel.</summary>
  Nc,
  /// <summary><c>#3006</c>: the control stops and shows a message; <see cref="MacroBlock.Text"/> is the message.</summary>
  MessageStop,
  /// <summary>
  /// With <see cref="MacroRunner.MarkLines"/>: the line of the main program executed next, before its blocks;
  /// <see cref="MacroBlock.Line"/> is its index in <see cref="MacroProgram.Lines"/>, the text is empty.
  /// </summary>
  Line,
}

/// <summary>A block the macro program gives the kernel, with the program and the line it comes from.</summary>
public sealed record MacroBlock(string Text, string Program, int Line, MacroBlockKind Kind = MacroBlockKind.Nc);

/// <summary>
/// Executes a program as the Fanuc control executes custom macros: variables, <c>IF</c>, <c>GOTO</c>,
/// <c>WHILE … DO … END</c>, <c>M98</c>, <c>G65</c>, <c>M99</c>, calls of programs by configured codes; gives the kernel
/// the NC blocks with every variable replaced by its value (<c>G1 Z[#26]</c> becomes <c>G1 Z-12.5</c>).
/// A program is found first among <c>external</c> (the folder of the machine's programs), then in the NC program.
/// </summary>
public sealed class MacroRunner : IMacroVariables
{
  /// <summary>
  /// Codes the macro runner executes itself, not a register of the interpreter: the editor shows them as read.
  /// </summary>
  public static IReadOnlyCollection<string> OwnCodes { get; } = ["G65", "G66", "G67"];

  /// <summary>Calls of macro programs nested deeper are an alarm of the control.</summary>
  public const int MaxMacroLevels = 5;
  /// <summary>Calls of subprograms and macro programs together nested deeper are an alarm.</summary>
  public const int MaxCallLevels = 15;

  private sealed class Frame(MacroProgram program, double?[] locals, bool isMacro)
  {
    public MacroProgram Program = program;
    public int Line;
    public double?[] Locals = locals;
    public double?[]? Arguments;
    public int Repeats = 1;
    public bool IsMacro = isMacro;
    public bool InForeignSection;
    /// <summary>The program of a cycle called at a point: its G00…G03 do not end the cycle.</summary>
    public bool IsCycleCall;
    /// <summary>The program of a modal call (G66) after a move: its moves do not call it again.</summary>
    public bool IsModalCall;
  }

  /// <summary>A line without its comments, in upper case; the first comment is kept for <c>#3000</c> and <c>#3006</c>.</summary>
  private sealed record CleanLine(string Code, string Comment);

  private readonly MacroLibrary _nc;
  private readonly MacroLibrary _external;
  private readonly IReadOnlyDictionary<string, MacroCall> _calls;
  /// <summary>The cycle called at every point (<c>G81</c>), or <c>null</c> in G80.</summary>
  private MacroCall? _cycle;
  private string _cycleCode = "";
  /// <summary>The remembered values of the cycle, to the next start of a cycle after G80.</summary>
  private readonly Dictionary<string, MacroWord> _cycleMemory = [];
  /// <summary>The modal call of G66: the program, its repeats and arguments; <c>null</c> in G67.</summary>
  private (string Program, int Repeats, double?[] Locals)? _modalCall;
  private readonly Dictionary<int, double?> _common = [];
  private readonly MacroMachineState _state;
  private readonly List<Frame> _frames = [];
  private readonly Dictionary<MacroProgram, CleanLine[]> _clean = [];
  private readonly List<string> _warnings = [];
  private readonly HashSet<string> _warned = [];
  private bool _finished;

  /// <param name="nc">The NC program: its first program is the main one, the others are its subprograms.</param>
  /// <param name="external">The programs of the machine, found before the ones of the NC program.</param>
  /// <param name="calls">Codes that call a program (<c>G100</c> → <c>O9010</c>, <c>G81</c> → <c>O9081</c> as a cycle).</param>
  public MacroRunner(MacroLibrary nc, MacroLibrary external, IReadOnlyDictionary<string, MacroCall>? calls = null)
  {
    _nc = nc;
    _external = external;
    _calls = calls ?? new Dictionary<string, MacroCall>();
    _state = new MacroMachineState(Warn);
  }

  /// <summary>
  /// Command words of the machine (<c>WZW</c>): given to the kernel as they are, like a code; a word of the block that
  /// is neither one of them nor a word of the macro language is skipped with a warning. Words of <c>calls</c> are added
  /// by themselves.
  /// </summary>
  public IReadOnlyCollection<string> CommandWords
  {
    get => _words;
    init => _words = new HashSet<string>(value.Select(w => w.ToUpperInvariant()), StringComparer.Ordinal);
  }

  private readonly HashSet<string> _words = new(StringComparer.Ordinal);

  /// <summary>
  /// Marks every line of the main program before it is executed (<see cref="MacroBlockKind.Line"/>), also a line
  /// executed again by a jump back; the lines of called programs are not marked. The interpreter gives the kernel the
  /// blocks of each line of the NC program at that line, so that the simulation shows the line being executed.
  /// </summary>
  public bool MarkLines { get; init; }

  /// <summary>Executed blocks after which the program is taken for an endless loop.</summary>
  public int MaxBlocks { get; init; } = 1_000_000;

  /// <summary>The program ended with M30 or M2: the kernel stops at that block by itself.</summary>
  public bool ProgramEnded { get; private set; }

  /// <summary>Warnings for the machine user, each once.</summary>
  public IReadOnlyList<string> Warnings => _warnings;

  /// <summary>
  /// Whether the NC program needs the macro runner: it has variables, jumps, loops or calls of programs, or a code
  /// that calls a program. Without them the kernel reads it as before.
  /// </summary>
  public static bool IsNeeded(MacroLibrary nc, IEnumerable<string> callCodes)
  {
    var codes = callCodes.ToHashSet(StringComparer.Ordinal);
    foreach (MacroProgram program in nc.Programs.Values)
      foreach (string line in program.Lines)
      {
        string code = Clean(line).Code;
        if (code.Contains('#') || code.Contains("GOTO") || code.Contains("WHILE") || code.Contains("IF") || code.Contains("##"))
          return true;
        foreach (string word in WordsOf(code))
          if (word is "G65" or "G66" or "M98" || codes.Contains(word))
            return true;
        foreach (string word in LetterWordsOf(code))
          if (codes.Contains(word))
            return true; // a command word that calls a program (WZW)
      }
    return false;
  }

  /// <summary>Runs of two or more letters of a block: <c>WZW</c>, <c>GOTO</c>.</summary>
  private static IEnumerable<string> LetterWordsOf(string code)
  {
    for (int i = 0; i < code.Length; i++)
    {
      if (!char.IsAsciiLetter(code[i]) || (i > 0 && char.IsAsciiLetter(code[i - 1])))
        continue;
      int end = i + 1;
      while (end < code.Length && char.IsAsciiLetter(code[end]))
        end++;
      if (end - i > 1)
        yield return code[i..end];
    }
  }

  /// <summary>Codes of the words of a block, roughly: <c>G1</c>, <c>M98</c>, <c>G83.1</c>.</summary>
  private static IEnumerable<string> WordsOf(string code)
  {
    for (int i = 0; i < code.Length; i++)
    {
      if (!char.IsAsciiLetter(code[i]) || (i > 0 && char.IsAsciiLetter(code[i - 1])))
        continue;
      int end = i + 1;
      while (end < code.Length && (char.IsAsciiDigit(code[end]) || code[end] == '.'))
        end++;
      if (end > i + 1)
        yield return CommandCode.Normalize(code[i..end]);
    }
  }

  /// <summary>Executes the main program from a line of it, block by block.</summary>
  /// <exception cref="MacroException">An alarm of the control.</exception>
  public IEnumerable<MacroBlock> Run(int startLine = 0)
  {
    MacroProgram main = _nc.First ?? throw new MacroException("", 0, "в УП нет ни одного кадра.");
    _frames.Add(new Frame(main, new double?[34], isMacro: false) { Line = startLine });
    int executed = 0;

    while (!_finished && _frames.Count > 0)
    {
      Frame frame = _frames[^1];
      CleanLine[] lines = CleanLines(frame.Program);
      if (frame.Line >= lines.Length)
      {
        if (_frames.Count == 1)
          yield break;
        Warn($"{Name(frame.Program)}: программа закончилась без M99 — возврат в вызвавшую программу.");
        Return(frame, null);
        continue;
      }

      int index = frame.Line++;
      if (MarkLines && _frames.Count == 1)
        yield return new MacroBlock("", frame.Program.Name, index, MacroBlockKind.Line);
      if (++executed > MaxBlocks)
        throw Alarm(frame, index, $"выполнено больше {MaxBlocks} кадров — похоже на бесконечный цикл.");

      MacroBlock? block;
      try
      {
        block = Execute(frame, index, lines[index]);
      }
      catch (MacroLineException e)
      {
        throw Alarm(frame, index, e.Message);
      }
      if (block != null)
        yield return block;
    }
  }

  private MacroException Alarm(Frame frame, int index, string message) =>
    new(frame.Program.Name, frame.Program.FirstLine + index, message);

  /// <summary>Executes a line; returns the block for the kernel, or <c>null</c>.</summary>
  private MacroBlock? Execute(Frame frame, int index, CleanLine line)
  {
    string code = line.Code;
    if (code.TrimStart().StartsWith("##", StringComparison.Ordinal))
    {
      // a section the control does not have (another language): skipped to its end
      frame.InForeignSection = !code.Contains("NATIVE", StringComparison.Ordinal);
      if (frame.InForeignSection)
        Warn($"{Name(frame.Program)}: фрагмент «{code.Trim()}» не на языке Fanuc — пропущен.");
      return null;
    }
    if (frame.InForeignSection)
      return null;

    var s = new MacroScanner(code);
    s.SkipSpaces();
    if (s.Current == '/')
      s.Position++; // block skip switch off: the block is executed
    string label = ReadLabel(s);
    var expression = new MacroExpression(s, this);

    switch (s.PeekLetters())
    {
      case "IF":
        s.Position += 2;
        if (!s.Accept('['))
          throw new MacroLineException("после IF нужно условие в скобках [ ].");
        bool condition = (expression.Read() ?? 0) != 0;
        if (!s.Accept(']'))
          throw new MacroLineException("не закрыта скобка условия IF.");
        if (s.AcceptWord("GOTO"))
        {
          int target = ReadTarget(expression);
          if (condition)
            Jump(frame, index, target);
          return null;
        }
        if (s.AcceptWord("THEN"))
        {
          if (condition)
            Assign(frame, s, expression, line.Comment, index);
          return null;
        }
        throw new MacroLineException("после условия IF нужно GOTO или THEN.");

      case "GOTO":
        s.Position += 4;
        Jump(frame, index, ReadTarget(expression));
        return null;

      case "WHILE":
        s.Position += 5;
        if (!s.Accept('['))
          throw new MacroLineException("после WHILE нужно условие в скобках [ ].");
        bool loop = (expression.Read() ?? 0) != 0;
        if (!s.Accept(']'))
          throw new MacroLineException("не закрыта скобка условия WHILE.");
        if (!s.AcceptWord("DO"))
          throw new MacroLineException("после условия WHILE нужно DO.");
        int number = ReadLoopNumber(s);
        if (!loop)
          frame.Line = FindEnd(frame, index, number) + 1;
        return null;

      case "DO":
        s.Position += 2;
        ReadLoopNumber(s); // an endless loop: left by GOTO
        return null;

      case "END":
        s.Position += 3;
        frame.Line = FindDo(frame, index, ReadLoopNumber(s));
        return null;
    }

    s.SkipSpaces();
    if (s.Current == '#')
    {
      Assign(frame, s, expression, line.Comment, index);
      if (TakeMessageStop() is { } message)
        return new MacroBlock(message, frame.Program.Name, frame.Program.FirstLine + index, MacroBlockKind.MessageStop);
      return null;
    }

    return ExecuteNcBlock(frame, index, s, label);
  }

  private string? _messageStop;

  private string? TakeMessageStop()
  {
    string? message = _messageStop;
    _messageStop = null;
    return message;
  }

  /// <summary>A block number at the start of the block (<c>N10</c>), or empty.</summary>
  private static string ReadLabel(MacroScanner s)
  {
    s.SkipSpaces();
    if (s.Current != 'N' || !char.IsAsciiDigit(s.Next))
      return "";
    int start = s.Position++;
    while (!s.AtEnd && char.IsAsciiDigit(s.Current))
      s.Position++;
    return s.Text[start..s.Position];
  }

  private static int ReadTarget(MacroExpression expression)
  {
    double value = expression.ReadNumber();
    if (value != Math.Floor(value) || value < 0)
      throw new MacroLineException($"номер кадра для перехода {MacroExpression.Format(value)} должен быть целым.");
    return (int)value;
  }

  private static int ReadLoopNumber(MacroScanner s)
  {
    s.SkipSpaces();
    if (!char.IsAsciiDigit(s.Current))
      throw new MacroLineException("после DO и END нужен номер цикла (1, 2, 3).");
    return (int)MacroScanner.ParseNumber(s.ReadNumberText());
  }

  /// <summary><c>#i = expression</c>; <c>#3000</c> is an alarm, <c>#3006</c> a stop with a message.</summary>
  private void Assign(Frame frame, MacroScanner s, MacroExpression expression, string comment, int index)
  {
    if (!s.Accept('#'))
      throw new MacroLineException("после THEN нужно присваивание #i=… .");
    int number = expression.ReadVariableNumber();
    if (!s.Accept('='))
      throw new MacroLineException($"после #{number} нужен знак =.");
    double? value = expression.Read();
    s.SkipSpaces();
    if (!s.AtEnd)
      throw new MacroLineException($"лишнее в кадре после присваивания: «{s.Text[s.Position..].Trim()}».");

    switch (number)
    {
      case 3000:
        throw new MacroLineException($"тревога {MacroExpression.Format(value ?? 0).TrimEnd('.')}{(comment.Length > 0 ? " " + comment : "")}.");
      case 3006:
        _messageStop = comment.Length > 0 ? comment : $"останов #3006={MacroExpression.Format(value ?? 0).TrimEnd('.')}";
        return;
    }
    Set(frame, number, value);
  }

  /// <summary>An NC block: the variables of its words are computed; calls and the end of a program are executed.</summary>
  private MacroBlock? ExecuteNcBlock(Frame frame, int index, MacroScanner s, string label)
  {
    var words = new List<MacroWord>();
    while (true)
    {
      s.SkipSpaces();
      if (s.AtEnd)
        break;
      if (ReadWord(s) is { } word)
        words.Add(word);
    }
    int line = frame.Program.FirstLine + index;

    if (words.Any(w => w.Is('G', 67)))
    {
      _modalCall = null;
      words = words.Where(w => !w.Is('G', 67)).ToList();
      if (words.Count == 0)
        return null;
    }
    if (words.Any(w => w.Is('G', 66)))
    {
      // G66 P… L… with arguments: the program is called after every next block with a move, to G67
      MacroWord program = Required(words, 'P', "G66");
      _modalCall = (MacroProgram.NameOf(ProgramNumber(program)), RepeatsOf(words),
                    ArgumentsOf(words.Where(w => !w.Is('G', 66) && w.Address is not "P" and not "L").ToList()));
      FindProgram(_modalCall.Value.Program); // a missing program is an alarm here, as on the control
      return null;
    }
    if (words.Any(w => w.Is('G', 65)))
    {
      CallMacro(frame, Required(words, 'P', "G65"), RepeatsOf(words), words.Where(w => !w.Is('G', 65) && w.Address is not "P" and not "L").ToList());
      return null;
    }

    bool inCycleCall = _frames.Any(f => f.IsCycleCall);
    if (CalledProgram(words) is { } call)
    {
      if (call.Call.Cycle && !inCycleCall)
        return StartCycle(frame, line, label, words, call.Word, call.Code, call.Call);
      int repeats = RepeatsOf(words);
      var given = words.Where(w => w != call.Word && w.Address != "L").ToList();
      if (repeats > 0)
        CallMacro(frame, call.Call.Program, repeats, CallArguments(call.Call, call.Code, given));
      return null;
    }
    if (_cycle != null && !inCycleCall)
    {
      if (words.Any(w => w.Is('G', 80) || w.Is('G', 0) || w.Is('G', 1) || w.Is('G', 2) || w.Is('G', 3)))
        CancelCycle(forget: words.Any(w => w.Is('G', 80)));
      else if (!words.Any(w => w.Is('M', 98) || w.Is('M', 99) || w.Is('M', 30) || w.Is('M', 2)))
        return CycleBlock(frame, line, label, words);
    }

    // the words for the kernel; M98, M99 with their P and L are executed here
    bool subprogram = words.Any(w => w.Is('M', 98)), back = words.Any(w => w.Is('M', 99));
    bool end = words.Any(w => w.Is('M', 30) || w.Is('M', 2));
    var nc = words.Where(w => !((subprogram || back) && (w.Is('M', 98) || w.Is('M', 99) || w.Address is "P" or "L"))).ToList();

    MacroBlock? block = null;
    if (nc.Count > 0)
    {
      _state.Apply(nc);
      string text = string.Join(" ", (label.Length > 0 ? [label] : Array.Empty<string>()).Concat(nc.Select(w => w.Text)));
      block = new MacroBlock(text, frame.Program.Name, line);
    }

    // G66: after the move of the block its program is called (not by the moves of that program itself)
    if (_modalCall is { } modal && modal.Repeats > 0 && !_frames.Any(f => f.IsModalCall)
        && nc.Any(w => w.Address is "X" or "Y" or "Z" or "A" or "B" or "C" or "U" or "V" or "W"))
      CallMacro(frame, modal.Program, modal.Repeats, modal.Locals, modalCall: true);

    if (subprogram)
      CallSubprogram(frame, words);
    else if (back)
      Return(frame, words.FirstOrDefault(w => w.Address == "P") is { Value: { } p } ? (int)p : null);
    if (end)
      _finished = ProgramEnded = true;
    return block;
  }

  /// <summary>A word: an address and a number (<c>X10.</c>, as written), a variable (<c>Z#26</c>, <c>X-#1</c>) or an expression (<c>G[#99]</c>).</summary>
  private MacroWord? ReadWord(MacroScanner s)
  {
    int start = s.Position;
    string address;
    if (s.Current == ',' && char.IsAsciiLetter(s.Next))
    {
      address = "," + s.Next;
      s.Position += 2;
    }
    else if (char.IsAsciiLetter(s.Current))
    {
      string letters = s.PeekLetters();
      if (letters.Length > 1)
      {
        if (_words.Contains(letters) || (_calls.ContainsKey(letters) && CommandCode.IsWord(letters)))
        {
          // a command word of the machine (WZW): a word without a value
          s.Position += letters.Length;
          return new MacroWord(letters, letters, null, Literal: true, HasPoint: false);
        }
        if (letters is "DPRNT" or "BPRNT" or "POPEN" or "PCLOS")
        {
          Warn($"вывод данных {letters} не симулируется — пропущен.");
          s.Position = s.Text.Length;
          return null;
        }
        // a word the macro language does not know (NONAME 02 — the name of the program by a postprocessor): skipped
        // with its number, as the kernel skips it when it reads the program itself
        Warn($"непонятное слово «{letters}» пропущено.");
        s.Position += letters.Length;
        s.SkipSpaces();
        if (s.Current is '-' or '+')
          s.Position++;
        while (!s.AtEnd && (char.IsAsciiDigit(s.Current) || s.Current == '.'))
          s.Position++;
        return null;
      }
      address = letters;
      s.Position++;
    }
    else
      throw new MacroLineException($"непонятный символ «{s.Current}».");

    s.SkipSpaces();
    bool negative = false;
    if (s.Current is '-' or '+' && s.Next is '#' or '[')
    {
      negative = s.Current == '-';
      s.Position++;
    }

    if (s.Current is '#' or '[')
    {
      var expression = new MacroExpression(s, this);
      double? value;
      if (s.Current == '#')
      {
        s.Position++;
        value = Get(expression.ReadVariableNumber());
      }
      else
      {
        s.Position++;
        value = expression.Read();
        if (!s.Accept(']'))
          throw new MacroLineException($"не закрыта скобка «]» у {address}.");
      }
      if (value is not { } v)
        return null; // a vacant variable: the word is not given
      v = negative ? -v : v;
      return new MacroWord(address, address + FormatValue(address, v), v, Literal: false, HasPoint: true);
    }

    // a number as written: the kernel reads it with the rules of the address (X10 is 0.01 mm)
    int numberStart = s.Position;
    if (s.Current is '-' or '+')
      s.Position++;
    while (!s.AtEnd && (char.IsAsciiDigit(s.Current) || s.Current == '.'))
      s.Position++;
    string number = s.Text[numberStart..s.Position];
    double? literal = double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : null;
    return new MacroWord(address, s.Text[start..s.Position].Replace(" ", ""), literal, Literal: true, HasPoint: number.Contains('.'));
  }

  /// <summary>Codes (G, M, T …) without a point when the value is whole: <c>G90</c>, <c>P1000</c>; the rest always with one.</summary>
  private static string FormatValue(string address, double value)
  {
    if (address.Length == 1 && "GMTHDNOPLS".Contains(address[0]) && value == Math.Round(value))
      return ((long)value).ToString(CultureInfo.InvariantCulture);
    if (address == "G")
      return value.ToString("0.###", CultureInfo.InvariantCulture);
    return MacroExpression.Format(value);
  }

  private static MacroWord Required(List<MacroWord> words, char address, string command) =>
    words.FirstOrDefault(w => w.Address == address.ToString() && w.Value != null) is { Address: not null } word
      ? word
      : throw new MacroLineException($"у {command} нет {address} — номера программы.");

  private static int RepeatsOf(List<MacroWord> words)
  {
    if (words.FirstOrDefault(w => w.Address == "L") is not { Value: { } l })
      return 1;
    if (l < 0 || l != Math.Floor(l))
      throw new MacroLineException($"число повторов L{MacroExpression.Format(l)} должно быть целым.");
    return (int)l;
  }

  /// <summary>A word of the block that calls a program by the configuration (<c>G100</c> → <c>O9010</c>).</summary>
  private (MacroWord Word, string Code, MacroCall Call)? CalledProgram(List<MacroWord> words)
  {
    if (_calls.Count == 0)
      return null;
    foreach (MacroWord word in words)
    {
      if (word.Address.Length > 1 && word.Value == null && _calls.TryGetValue(word.Address, out MacroCall? byWord))
        return (word, word.Address, byWord);
      if (word.Address is not ("G" or "M") || word.Value is not { } value)
        continue;
      string code = CommandCode.Normalize(word.Address + value.ToString(CultureInfo.InvariantCulture));
      if (_calls.TryGetValue(code, out MacroCall? call))
        return (word, code, call);
    }
    return null;
  }

  // ----- cycles -----

  /// <summary>
  /// The block of a cycle code (<c>G81 X10 Y20 Z-5 R2</c>): the cycle is called at this point and at every next point,
  /// to G80 or G00…G03. A start after G80 forgets the remembered values; another cycle keeps them.
  /// </summary>
  private MacroBlock? StartCycle(Frame frame, int line, string label, List<MacroWord> words, MacroWord codeWord, string code, MacroCall call)
  {
    _cycle = call;
    _cycleCode = code;
    if (codeWord.Address == "G" && codeWord.Value is { } value)
      _state.SetCycle(value);
    return CycleBlock(frame, line, label, words.Where(w => w != codeWord).ToList(), start: true);
  }

  /// <summary>
  /// Ends the cycle. G80 also forgets its remembered values; G00…G03 keep them, as the cycle of the kernel does: a
  /// block with the code of the cycle alone (<c>G81</c> after <c>G00 X… Y…</c>) drills again with them.
  /// </summary>
  private void CancelCycle(bool forget)
  {
    if (forget)
      _cycleMemory.Clear();
    _cycle = null;
    _cycleCode = "";
    _state.SetCycle(80);
  }

  /// <summary>
  /// A block while a cycle is active. Its G codes, the axes of the plane (X Y in G17) and the words the cycle has no
  /// setting for go to the kernel as a rapid move to the point; then the program of the cycle is called with the values
  /// of the block and the remembered ones. A block without X, Y or Z only remembers its values (as L0), unless it starts
  /// the cycle: the block of the code of the cycle drills at the current point.
  /// </summary>
  private MacroBlock? CycleBlock(Frame frame, int line, string label, List<MacroWord> words, bool start = false)
  {
    MacroCall call = _cycle!;
    (string first, string second) = _state.Get(4002) switch
    {
      18 => ("Z", "X"),
      19 => ("Y", "Z"),
      _ => ("X", "Y"),
    };
    var arguments = new List<MacroWord>();
    var move = new List<MacroWord>();
    foreach (MacroWord word in words)
    {
      bool axis = word.Address == first || word.Address == second;
      bool setting = call.IsExplicit ? call.Find(word.Address) != null : word.Address is not ("G" or "L" or ",C" or ",R");
      if (word.Address == "G" || axis || (!setting && word.Address != "L"))
        move.Add(word);
      if (word.Address is not ("G" or "L") && (setting || axis))
        arguments.Add(word);
    }

    int repeats = RepeatsOf(words);
    bool point = (start || words.Any(w => w.Address is "X" or "Y" or "Z")) && repeats > 0;
    if (repeats > 1)
      Warn($"повтор L{repeats} в цикле {_cycleCode} не симулируется — цикл выполнен один раз.");

    MacroBlock? block = null;
    bool axes = move.Any(w => w.Address == first || w.Address == second);
    if (move.Count > 0 || label.Length > 0)
    {
      if (axes && !move.Any(w => w.Is('G', 0)))
        move.Insert(0, new MacroWord("G", "G0", 0, Literal: true, HasPoint: false));
      _state.Apply(move);
      string text = string.Join(" ", (label.Length > 0 ? [label] : Array.Empty<string>()).Concat(move.Select(w => w.Text)));
      if (text.Length > 0)
        block = new MacroBlock(text, frame.Program.Name, line);
    }

    double?[] locals = CallArguments(call, _cycleCode, arguments, checkRequired: point);
    if (point)
      CallMacro(frame, call.Program, 1, locals, cycleCall: true);
    return block;
  }

  /// <summary>
  /// The local variables of a call by a configured code: each value to the variable set for its address, or, when no
  /// address has one, by the Fanuc rules. A cycle remembers its values marked to be remembered and takes the ones the
  /// block does not have. A required address that is neither in the block nor remembered is an alarm.
  /// </summary>
  private double?[] CallArguments(MacroCall call, string code, List<MacroWord> words, bool checkRequired = true)
  {
    var given = words.Where(w => w.Value != null && w.Address is not ("N" or "O")).ToList();
    if (call.Cycle)
    {
      foreach (MacroWord word in given)
        if (call.Find(word.Address) is { Modal: true })
          _cycleMemory[word.Address] = word;
      foreach (MacroCallArgument argument in call.Arguments.Where(a => a.Modal))
        if (given.All(w => w.Address != argument.Address.ToString()) && _cycleMemory.TryGetValue(argument.Address.ToString(), out MacroWord kept))
          given.Add(kept);
    }

    if (checkRequired)
      foreach (MacroCallArgument argument in call.Arguments.Where(a => a.Required))
        if (given.All(w => w.Address != argument.Address.ToString()))
          throw new MacroLineException(call.Cycle
            ? $"{argument.Address} не задан в цикле {code}{(call.Find(argument.Address.ToString()) is { Modal: true } ? " и не запомнен с прошлых точек" : "")}."
            : $"{argument.Address} не задан в вызове {code}.");

    if (!call.IsExplicit)
      return ArgumentsOf(given);

    var locals = new double?[34];
    foreach (MacroWord word in given)
    {
      if (call.Find(word.Address) is { Variable: { } variable })
        locals[variable] = word.Measure;
      else if (!call.Cycle && call.Find(word.Address) == null && word.Address != "G")
        Warn($"{code}: адрес {word.Address} не передаётся программе {MacroProgram.NormalizeName(call.Program)} — у него нет переменной в настройке команды.");
    }
    return locals;
  }

  /// <summary>G65 P…: a program with its own local variables, the words of the block as arguments.</summary>
  private void CallMacro(Frame caller, MacroWord programWord, int repeats, List<MacroWord> arguments)
  {
    if (repeats > 0)
      CallMacro(caller, MacroProgram.NameOf(ProgramNumber(programWord)), repeats, ArgumentsOf(arguments));
  }

  private void CallMacro(Frame caller, string name, int repeats, double?[] locals, bool cycleCall = false, bool modalCall = false)
  {
    name = MacroProgram.NormalizeName(name);
    MacroProgram program = FindProgram(name);
    if (_frames.Count(f => f.IsMacro) >= MaxMacroLevels)
      throw new MacroLineException($"вызов {name}: больше {MaxMacroLevels} уровней вложенных макропрограмм.");
    CheckLevels(name);

    _frames.Add(new Frame(program, (double?[])locals.Clone(), isMacro: true) { Arguments = locals, Repeats = repeats, IsCycleCall = cycleCall, IsModalCall = modalCall });
  }

  /// <summary>M98 P… L…: a subprogram with the local variables of the caller.</summary>
  private void CallSubprogram(Frame caller, List<MacroWord> words)
  {
    MacroWord p = Required(words, 'P', "M98");
    int repeats = RepeatsOf(words), number = ProgramNumber(p);
    // P30010 without L: 3 times O0010
    if (p.Literal && words.All(w => w.Address != "L"))
    {
      string digits = p.Text[1..].TrimStart('+');
      if (digits.Length > 4 && !digits.Contains('.'))
      {
        repeats = int.Parse(digits[..^4], CultureInfo.InvariantCulture);
        number = int.Parse(digits[^4..], CultureInfo.InvariantCulture);
      }
    }
    if (repeats == 0)
      return;
    string name = MacroProgram.NameOf(number);
    MacroProgram program = FindProgram(name);
    CheckLevels(name);
    _frames.Add(new Frame(program, caller.Locals, isMacro: false) { Repeats = repeats });
  }

  private void CheckLevels(string name)
  {
    if (_frames.Count > MaxCallLevels)
      throw new MacroLineException($"вызов {name}: больше {MaxCallLevels} уровней вложенных подпрограмм.");
  }

  private static int ProgramNumber(MacroWord word)
  {
    double value = word.Value ?? 0;
    if (value <= 0 || value != Math.Floor(value))
      throw new MacroLineException($"номер программы {word.Text} должен быть целым положительным.");
    return (int)value;
  }

  /// <summary>The program of a call: first of the machine, then of the NC program.</summary>
  private MacroProgram FindProgram(string name) =>
    _external.Find(name) ?? _nc.Find(name)
    ?? throw new MacroLineException($"программа {name} не найдена ни в папке {MacroLibrary.FolderName}, ни в УП.");

  /// <summary>
  /// The local variables of a macro call from its arguments: A #1, B #2, C #3, I #4, J #5, K #6, D #7, E #8, F #9,
  /// H #11, M #13, Q #17, R #18, S #19, T #20, U #21, V #22, W #23, X #24, Y #25, Z #26; I J K given again go to
  /// #7 #8 #9, #10 #11 #12 … (argument specification II).
  /// </summary>
  private static double?[] ArgumentsOf(List<MacroWord> arguments)
  {
    var locals = new double?[34];
    int ijkSet = 0;
    string seen = "";
    foreach (MacroWord word in arguments)
    {
      if (word.Address.Length != 1 || word.Value == null || word.Address is "N" or "O" or "G")
        continue;
      char a = word.Address[0];
      int index;
      if (a is 'I' or 'J' or 'K')
      {
        if (seen.Contains(a) || (seen.Length > 0 && "IJK".IndexOf(a) < "IJK".IndexOf(seen[^1])))
        {
          ijkSet++;
          seen = "";
        }
        seen += a;
        index = 4 + 3 * ijkSet + "IJK".IndexOf(a);
        if (index > 33)
          throw new MacroLineException("больше 10 групп аргументов I J K.");
      }
      else
      {
        index = MacroCall.FanucVariable(a) ?? 0;
        if (index == 0)
          throw new MacroLineException($"адрес {a} не может быть аргументом вызова.");
      }
      locals[index] = word.Measure;
    }
    return locals;
  }

  /// <summary>M99: the next repeat of the program, or back to the caller (to its block N<paramref name="label"/>).</summary>
  private void Return(Frame frame, int? label)
  {
    if (_frames.Count == 1)
    {
      if (label is { } n)
      {
        frame.Line = FindLabel(frame, frame.Line - 1, n);
        return;
      }
      Warn("M99 в основной программе: на станке программа повторяется с начала, симуляция заканчивается здесь.");
      _finished = true;
      return;
    }
    if (--frame.Repeats > 0)
    {
      frame.Line = 0;
      frame.InForeignSection = false;
      if (frame.Arguments != null)
        frame.Locals = (double?[])frame.Arguments.Clone();
      return;
    }
    _frames.RemoveAt(_frames.Count - 1);
    if (label is { } target)
    {
      Frame caller = _frames[^1];
      caller.Line = FindLabel(caller, caller.Line - 1, target);
    }
  }

  private void Jump(Frame frame, int index, int label) => frame.Line = FindLabel(frame, index, label);

  /// <summary>The line of block N<paramref name="label"/>: searched after the line to the end, then from the start.</summary>
  private int FindLabel(Frame frame, int index, int label)
  {
    CleanLine[] lines = CleanLines(frame.Program);
    for (int pass = 0; pass < 2; pass++)
    {
      int from = pass == 0 ? index + 1 : 0, to = pass == 0 ? lines.Length : Math.Min(index + 1, lines.Length);
      for (int i = from; i < to; i++)
        if (LabelOf(lines[i].Code) == label)
          return i;
    }
    throw new MacroLineException($"кадр N{label} не найден в {Name(frame.Program)}.");
  }

  private static int? LabelOf(string code)
  {
    var s = new MacroScanner(code);
    s.SkipSpaces();
    if (s.Current == '/')
      s.Position++;
    string label = ReadLabel(s);
    return label.Length > 1 && int.TryParse(label.AsSpan(1), out int n) ? n : null;
  }

  private int FindEnd(Frame frame, int index, int number)
  {
    CleanLine[] lines = CleanLines(frame.Program);
    for (int i = index + 1; i < lines.Length; i++)
      if (Statement(lines[i].Code) == $"END{number}")
        return i;
    throw new MacroLineException($"нет END{number} для WHILE … DO{number}.");
  }

  private int FindDo(Frame frame, int index, int number)
  {
    CleanLine[] lines = CleanLines(frame.Program);
    for (int i = index - 1; i >= 0; i--)
    {
      string statement = Statement(lines[i].Code);
      if (statement == $"DO{number}" || (statement.StartsWith("WHILE", StringComparison.Ordinal) && statement.EndsWith($"DO{number}", StringComparison.Ordinal)))
        return i;
    }
    throw new MacroLineException($"END{number} без DO{number}.");
  }

  /// <summary>The block without spaces and its number: <c>WHILE[#1LT10]DO1</c>.</summary>
  private static string Statement(string code)
  {
    var s = new MacroScanner(code);
    s.SkipSpaces();
    if (s.Current == '/')
      s.Position++;
    ReadLabel(s);
    return s.Text[s.Position..].Replace(" ", "").Replace("\t", "");
  }

  // ----- variables -----

  double? IMacroVariables.Get(int number) => Get(number);

  private double? Get(int number)
  {
    Frame frame = _frames[^1];
    return number switch
    {
      0 => null,
      <= 33 => frame.Locals[number],
      < 100 => Common(number),
      < 1000 => _common.GetValueOrDefault(number),
      < 100000 => _state.Get(number),
      _ => _common.GetValueOrDefault(number),
    };

    double? Common(int n)
    {
      Warn($"#{n}: такой переменной на Fanuc нет (локальные #1…#33, общие #100…), используется как общая.");
      return _common.GetValueOrDefault(n);
    }
  }

  private void Set(Frame frame, int number, double? value)
  {
    switch (number)
    {
      case 0:
        throw new MacroLineException("#0 всегда пустая, присвоить ей нельзя.");
      case <= 33:
        frame.Locals[number] = value;
        break;
      case < 100:
        Warn($"#{number}: такой переменной на Fanuc нет (локальные #1…#33, общие #100…), используется как общая.");
        _common[number] = value;
        break;
      case < 1000:
      case >= 100000:
        _common[number] = value;
        break;
      default:
        _state.Set(number, value);
        break;
    }
  }

  // ----- lines -----

  private CleanLine[] CleanLines(MacroProgram program)
  {
    if (!_clean.TryGetValue(program, out CleanLine[]? lines))
      _clean[program] = lines = program.Lines.Select(Clean).ToArray();
    return lines;
  }

  /// <summary>Upper case without comments <c>(…)</c>; the block ends at <c>;</c> and at <c>!</c>.</summary>
  private static CleanLine Clean(string line)
  {
    var code = new StringBuilder(line.Length);
    string comment = "";
    for (int i = 0; i < line.Length; i++)
    {
      char c = line[i];
      if (c == '(')
      {
        int close = line.IndexOf(')', i + 1);
        string text = close < 0 ? line[(i + 1)..] : line[(i + 1)..close];
        if (comment.Length == 0)
          comment = text.Trim();
        if (close < 0)
          break;
        i = close;
        code.Append(' ');
        continue;
      }
      if (c is ';' or '!')
        break;
      code.Append(char.ToUpperInvariant(c));
    }
    return new CleanLine(code.ToString().TrimEnd(), comment);
  }

  private static string Name(MacroProgram program) => program.Name.Length > 0 ? program.Name : "УП";

  private void Warn(string message)
  {
    if (_warned.Add(message))
      _warnings.Add(message);
  }
}
