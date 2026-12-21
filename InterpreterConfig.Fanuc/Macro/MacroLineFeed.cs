#nullable enable
using System.Text;

namespace InterpreterConfig.Fanuc.Macro;

/// <summary>
/// The blocks of the macro runner shared out by the lines of the main program the kernel reads, one line after another:
/// each line gets the blocks the runner gives while it executes that line, with the blocks of the programs it calls. So
/// the simulation shows the line being executed. A line the runner jumps over gets nothing; the blocks of a jump back
/// (a loop) go to the line the loop goes back from, as the kernel cannot read a line again.
/// </summary>
public sealed class MacroLineFeed
{
  private readonly IEnumerator<MacroBlock> _blocks;
  private readonly string[] _keys;
  private MacroBlock? _next;
  private bool _finished;
  private bool _alarmGiven;
  /// <summary>The index of the line of the main program the kernel reads next, as far as known.</summary>
  private int _line;

  /// <summary>How far ahead a line the kernel reads is looked for among the lines of the main program.</summary>
  private const int SearchWindow = 500;

  /// <param name="runner">The runner of the NC program, with <see cref="MacroRunner.MarkLines"/>.</param>
  /// <param name="main">The main program as the kernel reads it (before the preprocessing of blocks): its lines are found by their text.</param>
  /// <param name="start">The index of the line of the main program the kernel starts at.</param>
  public MacroLineFeed(MacroRunner runner, MacroProgram main, int start = 0)
  {
    if (!runner.MarkLines)
      throw new ArgumentException("The runner must mark the lines (MarkLines).", nameof(runner));
    _blocks = runner.Run(start).GetEnumerator();
    _keys = main.Lines.Select(Key).ToArray();
    _line = start;
  }

  /// <summary>The program has nothing more to give: it ended, or stopped with an alarm that is already given.</summary>
  public bool Ended => _finished && _next == null && !HasAlarmToGive;

  /// <summary>The alarm the program stopped with, or <c>null</c>.</summary>
  public string? Alarm { get; private set; }

  private bool HasAlarmToGive => Alarm != null && !_alarmGiven;

  /// <summary>
  /// The blocks of a line the kernel reads, or <c>null</c> when it gives nothing: a line the runner jumps over, an
  /// assignment, a label, a line that is not one of the main program (<c>%</c>, <c>O1</c>).
  /// </summary>
  public MacroLineBlocks? Line(string text)
  {
    if (Ended)
      return null;
    int line = Find(text);
    if (line < 0)
      return null;
    _line = line + 1;
    if (Peek() is { Kind: MacroBlockKind.Line } mark && mark.Line > line)
      return null; // the runner jumped over this line
    var blocks = new MacroLineBlocks(this, line);
    return blocks.IsEmpty ? null : blocks;
  }

  /// <summary>A line without comments and spaces, in upper case: the lines the kernel reads are compared by it.</summary>
  public static string Key(string? line)
  {
    var key = new StringBuilder();
    bool comment = false;
    foreach (char c in line ?? "")
    {
      if (c == '(') comment = true;
      else if (c == ')') comment = false;
      else if (!comment && !char.IsWhiteSpace(c)) key.Append(char.ToUpperInvariant(c));
    }
    return key.ToString();
  }

  private int Find(string text)
  {
    string key = Key(text);
    int last = Math.Min(_keys.Length, _line + SearchWindow);
    for (int i = _line; i < last; i++)
    {
      if (_keys[i] == key)
        return i;
    }
    return -1;
  }

  /// <summary>The next block of the runner, not taken; <c>null</c> at the end. An exception ends the blocks with an alarm.</summary>
  internal MacroBlock? Peek()
  {
    if (_next != null || _finished)
      return _next;
    try
    {
      if (_blocks.MoveNext())
        _next = _blocks.Current;
      else
        _finished = true;
    }
    catch (MacroException ex)
    {
      Stop(ex.Text);
    }
    catch (Exception ex)
    {
      // an exception must not reach the kernel: it would discard the whole toolpath of the operation
      Stop("ошибка интерпретатора: " + ex.Message);
    }
    return _next;
  }

  internal void Take() => _next = null;

  /// <summary>The alarm, once: it is given at the line being executed.</summary>
  internal string? TakeAlarm()
  {
    if (!HasAlarmToGive)
      return null;
    _alarmGiven = true;
    return Alarm;
  }

  private void Stop(string alarm)
  {
    Alarm = alarm;
    _finished = true;
    _next = null;
  }
}

/// <summary>
/// The blocks of one line of the main program: from its mark to the mark of a later line. A block is computed when it is
/// asked for.
/// </summary>
public sealed class MacroLineBlocks
{
  private readonly MacroLineFeed _feed;
  private readonly int _line;
  private MacroBlock? _first;
  private bool _done;

  internal MacroLineBlocks(MacroLineFeed feed, int line)
  {
    _feed = feed;
    _line = line;
    _first = Read();
  }

  /// <summary>The index of the line in <see cref="MacroProgram.Lines"/> of the main program.</summary>
  public int MainLine => _line;

  /// <summary>Neither a block nor an alarm.</summary>
  public bool IsEmpty => _first == null && Alarm == null;

  /// <summary>The alarm the blocks ended with, or <c>null</c>.</summary>
  public string? Alarm { get; private set; }

  /// <summary>The next block (<see cref="MacroBlockKind.Nc"/> or <see cref="MacroBlockKind.MessageStop"/>); <c>null</c> at the end — then see <see cref="Alarm"/>.</summary>
  public MacroBlock? Next()
  {
    if (_first is { } first)
    {
      _first = null;
      return first;
    }
    return Read();
  }

  private MacroBlock? Read()
  {
    while (!_done)
    {
      MacroBlock? block = _feed.Peek();
      if (block == null)
      {
        _done = true;
        Alarm = _feed.TakeAlarm();
        return null;
      }
      if (block.Kind == MacroBlockKind.Line)
      {
        if (block.Line > _line)
        {
          _done = true; // the blocks of a later line
          return null;
        }
        _feed.Take(); // this line, a line before it the kernel did not give, or a line of a loop back to it
        continue;
      }
      _feed.Take();
      return block;
    }
    return null;
  }
}
