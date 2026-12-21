using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace InterpreterConfig;

/// <summary>What the logic of a command does: the interpreter executes it, a test records it.</summary>
public interface ILogicHost
{
  /// <summary>A dwell.</summary>
  void Dwell(double seconds);

  /// <summary>An action of the interpreter (<c>CoolantOn</c>).</summary>
  void CallMethod(string name);

  /// <summary>A warning shown to the user.</summary>
  void Warning(string text);

  /// <summary>An error shown to the user.</summary>
  void Error(string text);

  /// <summary>Switches to the coordinate system of the project with this number, as G54 does (54).</summary>
  void Origin(double number);
}

/// <summary>
/// The logic of a command written by the user in a text file, in the manner of the postprocessor programs:
/// <code>
/// program G4
///   if Defined(X) then
///     Delay X                  ! seconds
///   else if Defined(P) then begin
///     Delay P                  ! milliseconds
///   end else
///     Warning "G4 без времени"
/// end
/// </code>
/// <c>if … then … else …</c>, <c>begin … end</c>, <c>;</c> between statements, <c>!</c> starts a comment, words in any
/// case. The unit of <c>Delay X</c> is the unit of the argument X. <c>program … end</c> around the text is optional.
/// </summary>
public sealed class CommandLogic
{
  private readonly List<Statement> _statements;
  private readonly List<Use> _uses;

  private CommandLogic(List<Statement> statements, List<Use> uses)
  {
    _statements = statements;
    _uses = uses;
  }

  /// <summary>The help written at the top of a new logic file.</summary>
  public const string Help =
    "! if <условие> then <команда> else <команда>;   несколько команд — begin ... end;   ; — между командами\r\n" +
    "! Условия: Defined(X) — X записан в кадре;  X > 0  (=  <>  <  >  <=  >=);  and  or  not  ( )\r\n" +
    "! Команды: Delay X — пауза X в единицах аргумента;  Delay 2.5 — пауза 2,5 с;  Call CoolantOn — действие;\r\n" +
    "!          Origin 54 — система координат проекта с этим номером, как G54;  Origin P + 100 — номер из аргумента (+ - * /)\r\n" +
    "!          Warning \"текст\";  Error \"текст\"\r\n" +
    "! Секунды без точки — тысячные (X1000 = 1 с), миллисекунды пишутся без точки.\r\n";

  /// <summary>The help written at the top of a new file of the preprocessing of blocks.</summary>
  public const string PreprocessHelp =
    "! Предобработка кадров: выполняется для каждого кадра УП до того, как интерпретатор его прочтёт.\r\n" +
    "! Replace \"старое\", \"новое\" — заменить текст в кадре (все вхождения, регистр букв не важен).\r\n" +
    "!   {N} в образце — любое число, в замене {N} — это число как записано, {N + 53} — вычисленное (+ - * /).\r\n" +
    "!   Replace \"(UAO,{N})\", \"G{N + 53}\"   — (UAO,1) станет G54, (UAO,0) — G53.\r\n" +
    "! if Contains(\"текст\") then … — условие: текст есть в кадре;  and  or  not  ( );  begin ... end\r\n" +
    "! Warning \"текст\";  Error \"текст\"\r\n";

  /// <summary>Reads the logic; an error names its line.</summary>
  /// <exception cref="FormatException">The text is not valid logic.</exception>
  public static CommandLogic Parse(string text)
  {
    var uses = new List<Use>();
    var tokens = new Tokens(text, uses);
    bool program = tokens.Accept("program");
    if (program)
      tokens.Next("имя программы (program G4)");

    var statements = new List<Statement>();
    while (!tokens.AtEnd && !(program && tokens.Is("end")))
    {
      if (tokens.Accept(";"))
        continue;
      statements.Add(ReadStatement(tokens));
    }

    if (program)
      tokens.Expect("end", "в конце программы");
    if (!tokens.AtEnd)
      throw tokens.Error($"лишнее «{tokens.Peek}» после конца программы.");

    return new CommandLogic(statements, uses);
  }

  /// <summary>The argument addresses the logic reads.</summary>
  public IReadOnlyCollection<string> Addresses => _uses.Where(u => u.Address != null).Select(u => u.Address!).Distinct().ToList();

  /// <summary>The actions of the interpreter the logic calls.</summary>
  public IReadOnlyCollection<string> Methods => _uses.Where(u => u.Method != null).Select(u => u.Method!).Distinct().ToList();

  /// <summary>The statements that work on the text of a block: only the preprocessing of blocks has it.</summary>
  private static readonly HashSet<string> LineStatements = new(StringComparer.Ordinal) { "Replace", "Contains" };

  /// <summary>
  /// Returns why the logic cannot be the preprocessing of blocks, or <c>null</c>: a statement of a command (Delay,
  /// Call, Origin) or an argument — a block before it is read has no arguments.
  /// </summary>
  public string? CheckPreprocess()
  {
    foreach (Use use in _uses)
    {
      if (use.Statement is { } statement && !LineStatements.Contains(statement))
        return $"Строка {use.Line}: {statement} в предобработке кадров не выполняется — здесь только Replace, Contains, Warning, Error.";
      if (use.Address != null)
        return $"Строка {use.Line}: {use.Address} — у предобработки кадров нет аргументов; условие по тексту — Contains(\"…\").";
      if (use.Method != null)
        return $"Строка {use.Line}: Call в предобработке кадров не выполняется.";
    }

    return FindRepeatedCondition(_statements);
  }

  /// <summary>Executes the preprocessing of blocks on a block and returns its text for the interpreter.</summary>
  public string Preprocess(string line, ILogicHost host)
  {
    var text = new LineText { Text = line };
    var block = new Block(new Dictionary<string, string>(), [], host, text);
    foreach (Statement statement in _statements)
      statement.Run(block);
    return text.Text;
  }

  /// <summary>
  /// Returns why the logic cannot run with the arguments and the actions of its command, or <c>null</c>: an address
  /// the command has no argument for, a dwell of an argument that is not a time, an unknown action.
  /// </summary>
  public string? Check(IReadOnlyCollection<CommandArgument> arguments, IReadOnlyCollection<string> methods)
  {
    foreach (Use use in _uses)
    {
      if (use.Statement is { } statement && LineStatements.Contains(statement))
        return $"Строка {use.Line}: {statement} — только в предобработке кадров (меню «Сервис»), в логике команды текста кадра нет.";
      CommandArgument? argument = use.Address == null ? null : arguments.FirstOrDefault(a => a.Address == use.Address);
      if (use.Address != null && argument == null)
        return $"Строка {use.Line}: у команды нет аргумента {use.Address} — добавьте его в таблицу аргументов.";
      if (use.IsDwell && argument is { IsTime: false })
        return $"Строка {use.Line}: Delay {use.Address} — у аргумента {use.Address} единица «число», задайте секунды или миллисекунды.";
      if (use.Method != null && !methods.Contains(use.Method, StringComparer.Ordinal))
        return $"Строка {use.Line}: неизвестное действие {use.Method} (есть: {string.Join(", ", methods)}).";
    }

    return FindRepeatedCondition(_statements);
  }

  /// <summary>
  /// A condition of an <c>else if</c> chain that repeats an earlier one of the same chain: its branch never runs
  /// (<c>else if Defined(P) then Delay K</c> copied from the branch above).
  /// </summary>
  private static string? FindRepeatedCondition(IEnumerable<Statement> statements)
  {
    foreach (Statement statement in statements)
    {
      switch (statement)
      {
        case Sequence sequence when FindRepeatedCondition(sequence.Body) is { } inSequence:
          return inSequence;
        case If chain:
          var seen = new List<If>();
          Statement? link = chain;
          for (; link is If branch; link = branch.Otherwise)
          {
            if (seen.FirstOrDefault(s => s.Condition == branch.Condition) is { } earlier)
              return $"Строка {branch.Line}: это условие уже проверено в строке {earlier.Line} — ветвь никогда не выполнится.";
            seen.Add(branch);
            if (FindRepeatedCondition([branch.Then]) is { } inside)
              return inside;
          }

          if (link != null && FindRepeatedCondition([link]) is { } inElse)
            return inElse;
          break;
      }
    }

    return null;
  }

  /// <summary>Executes the logic.</summary>
  /// <param name="values">The arguments written in the block: address → value as written (<c>1500</c>, <c>1.5</c>).</param>
  /// <param name="arguments">The arguments of the command: the unit of a dwell.</param>
  /// <param name="host">What the statements do.</param>
  public void Run(IReadOnlyDictionary<string, string> values, IReadOnlyCollection<CommandArgument> arguments, ILogicHost host)
  {
    var block = new Block(values, arguments, host);
    foreach (Statement statement in _statements)
      statement.Run(block);
  }

  private static Statement ReadStatement(Tokens tokens)
  {
    if (tokens.Accept("begin"))
    {
      var body = new List<Statement>();
      while (!tokens.Accept("end"))
      {
        if (tokens.AtEnd)
          throw tokens.Error("begin без end.");
        if (!tokens.Accept(";"))
          body.Add(ReadStatement(tokens));
      }

      return new Sequence(body);
    }

    if (tokens.Accept("if"))
    {
      int line = tokens.LineOfLast;
      Condition condition = ReadCondition(tokens);
      tokens.Expect("then", "после условия");
      Statement then = ReadStatement(tokens);
      // "end else": the else of the nearest if, as in Pascal
      Statement? otherwise = tokens.Accept("else") ? ReadStatement(tokens) : null;
      return new If(line, condition, then, otherwise);
    }

    string word = tokens.Next("команда (if, begin, Delay, Call, Origin, Replace, Warning, Error)");
    switch (word.ToLowerInvariant())
    {
      case "delay":
        tokens.Note("Delay");
        return tokens.IsNumber ? new Delay(null, tokens.Number()) : new Delay(tokens.Address(isDwell: true), 0);
      case "call":
        tokens.Note("Call");
        return new Call(tokens.Method());
      case "origin":
        tokens.Note("Origin");
        return new OriginStatement(tokens.LineOfLast, ReadValue(tokens));
      case "replace":
      {
        int line = tokens.LineOfLast;
        tokens.Note("Replace");
        string pattern = tokens.Text();
        tokens.Expect(",", "между образцом и заменой (Replace \"(UAO,{N})\", \"G{N + 53}\")");
        return new ReplaceStatement(line, pattern, tokens.Text());
      }
      case "warning":
        return new Message(tokens.Text(), IsError: false);
      case "error":
        return new Message(tokens.Text(), IsError: true);
      case "then" or "else" or "end":
        throw tokens.Error($"«{word}» не на своём месте.", back: true);
      default:
        throw tokens.Error($"неизвестная команда «{word}» (if, begin, Delay, Call, Origin, Replace, Warning, Error).", back: true);
    }
  }

  private static Condition ReadCondition(Tokens tokens)
  {
    Condition left = ReadAnd(tokens);
    while (tokens.Accept("or"))
      left = new Or(left, ReadAnd(tokens));
    return left;
  }

  private static Condition ReadAnd(Tokens tokens)
  {
    Condition left = ReadNot(tokens);
    while (tokens.Accept("and"))
      left = new And(left, ReadNot(tokens));
    return left;
  }

  private static Condition ReadNot(Tokens tokens)
  {
    if (tokens.Accept("not"))
      return new Not(ReadNot(tokens));

    if (tokens.Accept("("))
    {
      Condition inner = ReadCondition(tokens);
      tokens.Expect(")", "после условия в скобках");
      return inner;
    }

    if (tokens.Accept("contains"))
    {
      tokens.Note("Contains");
      tokens.Expect("(", "после Contains");
      string text = tokens.Text();
      tokens.Expect(")", "после текста");
      return new Contains(text);
    }

    if (tokens.Accept("defined"))
    {
      tokens.Expect("(", "после Defined");
      string defined = tokens.Address(isDwell: false);
      tokens.Expect(")", "после адреса");
      return new Defined(defined);
    }

    string address = tokens.Address(isDwell: false);
    string comparison = tokens.Next("сравнение (=  <>  <  >  <=  >=)");
    if (comparison is not ("=" or "<>" or "<" or ">" or "<=" or ">="))
      throw tokens.Error($"ожидалось сравнение (=  <>  <  >  <=  >=), а не «{comparison}».", back: true);

    return new Compare(address, comparison, tokens.Number());
  }

  /// <summary>A value: numbers and arguments with + - * / and brackets (<c>P + 100</c>).</summary>
  private static Value ReadValue(Tokens tokens)
  {
    Value left = ReadTerm(tokens);
    while (tokens.Is("+") || tokens.Is("-"))
    {
      string sign = tokens.Next("знак");
      left = new Arithmetic(left, sign[0], ReadTerm(tokens));
    }
    return left;
  }

  private static Value ReadTerm(Tokens tokens)
  {
    Value left = ReadFactor(tokens);
    while (tokens.Is("*") || tokens.Is("/"))
    {
      string sign = tokens.Next("знак");
      left = new Arithmetic(left, sign[0], ReadFactor(tokens));
    }
    return left;
  }

  private static Value ReadFactor(Tokens tokens)
  {
    if (tokens.Accept("-"))
      return new Arithmetic(new Constant(0), '-', ReadFactor(tokens));
    if (tokens.Accept("("))
    {
      Value inner = ReadValue(tokens);
      tokens.Expect(")", "после значения в скобках");
      return inner;
    }
    return tokens.IsNumber ? new Constant(tokens.Number()) : new ArgumentValue(tokens.Address(isDwell: false));
  }

  /// <summary>
  /// A use of an argument, an action or a statement (<see cref="Statement"/>: Delay, Replace …), with its line:
  /// checked against the command or the preprocessing of blocks.
  /// </summary>
  private sealed record Use(int Line, string? Address, bool IsDwell, string? Method, string? Statement = null);

  /// <summary>The text of the block the preprocessing changes.</summary>
  private sealed class LineText
  {
    public string Text { get; set; } = "";
  }

  private sealed record Block(IReadOnlyDictionary<string, string> Values, IReadOnlyCollection<CommandArgument> Arguments,
                              ILogicHost Host, LineText? Line = null);

  private abstract class Statement
  {
    public abstract void Run(Block block);
  }

  private sealed class Sequence(List<Statement> body) : Statement
  {
    public List<Statement> Body => body;

    public override void Run(Block block)
    {
      foreach (Statement statement in body)
        statement.Run(block);
    }
  }

  private sealed class If(int line, Condition condition, Statement then, Statement? otherwise) : Statement
  {
    public int Line => line;

    public Condition Condition => condition;

    public Statement Then => then;

    public Statement? Otherwise => otherwise;

    public override void Run(Block block)
    {
      if (condition.Holds(block))
        then.Run(block);
      else
        otherwise?.Run(block);
    }
  }

  private sealed class Delay(string? address, double seconds) : Statement
  {
    public override void Run(Block block)
    {
      if (address == null)
      {
        block.Host.Dwell(seconds);
        return;
      }

      if (!block.Values.TryGetValue(address, out string? text))
      {
        block.Host.Warning($"Delay {address}: в кадре нет {address}.");
        return;
      }

      ArgumentUnit unit = block.Arguments.FirstOrDefault(a => a.Address == address)?.Unit ?? ArgumentUnit.Number;
      if (unit == ArgumentUnit.Number)
      {
        block.Host.Warning($"Delay {address}: у аргумента {address} единица «число», пауза не выполнена.");
        return;
      }

      double? value = CommandArgument.ToSeconds(unit, text, out bool pointNotAllowed);
      if (pointNotAllowed)
        block.Host.Warning($"{address}{text}: время в миллисекундах пишется без точки.");
      if (value is > 0)
        block.Host.Dwell(value.Value);
    }
  }

  private sealed class Call(string name) : Statement
  {
    public override void Run(Block block) => block.Host.CallMethod(name);
  }

  /// <summary><c>Origin …</c>: the coordinate system of the project with the number computed.</summary>
  private sealed class OriginStatement(int line, Value value) : Statement
  {
    public override void Run(Block block)
    {
      if (value.Compute(block.Values, out string? missing) is not { } number)
      {
        block.Host.Warning($"Origin: в кадре нет {missing}, система координат не переключена.");
        return;
      }
      if (number <= 0 || double.IsNaN(number) || double.IsInfinity(number))
      {
        block.Host.Error($"Origin: номер системы координат {number.ToString(CultureInfo.InvariantCulture)} (строка {line}) — должен быть больше 0.");
        return;
      }
      block.Host.Origin(number);
    }
  }

  private abstract record Value
  {
    /// <summary>The value, or <c>null</c> when an argument is not written in the block (named in <paramref name="missing"/>).</summary>
    public abstract double? Compute(IReadOnlyDictionary<string, string> values, out string? missing);
  }

  private sealed record Constant(double Number) : Value
  {
    public override double? Compute(IReadOnlyDictionary<string, string> values, out string? missing)
    {
      missing = null;
      return Number;
    }
  }

  private sealed record ArgumentValue(string Address) : Value
  {
    public override double? Compute(IReadOnlyDictionary<string, string> values, out string? missing)
    {
      missing = Address;
      if (!values.TryGetValue(Address, out string? text) ||
          !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        return null;
      missing = null;
      return value;
    }
  }

  private sealed record Arithmetic(Value Left, char Sign, Value Right) : Value
  {
    public override double? Compute(IReadOnlyDictionary<string, string> values, out string? missing)
    {
      if (Left.Compute(values, out missing) is not { } left || Right.Compute(values, out missing) is not { } right)
        return null;
      return Sign switch { '+' => left + right, '-' => left - right, '*' => left * right, _ => left / right };
    }
  }

  /// <summary>
  /// <c>Replace "образец", "замена"</c>: every occurrence of the pattern in the text of the block is replaced. <c>{N}</c>
  /// in the pattern is a number; in the replacement <c>{N}</c> is that number as written, <c>{N + 53}</c> a computed one.
  /// </summary>
  private sealed class ReplaceStatement : Statement
  {
    /// <summary>A number as a block has it: <c>1</c>, <c>-2.5</c>, <c>10.</c>, <c>.5</c>.</summary>
    private const string NumberPattern = @"[-+]?(?:\d+(?:\.\d*)?|\.\d+)";

    private readonly Regex _pattern;
    /// <summary>The replacement: texts and values; a value that is one number of the pattern is written as it was read.</summary>
    private readonly List<(string? Text, Value? Value, string? AsWritten)> _parts = [];

    public ReplaceStatement(int line, string pattern, string replacement)
    {
      if (pattern.Length == 0)
        throw new FormatException($"Строка {line}: образец Replace пустой.");

      var names = new HashSet<string>(StringComparer.Ordinal);
      var regex = new StringBuilder();
      foreach (var (text, inside) in Pieces(line, pattern))
      {
        if (inside == null)
        {
          regex.Append(Regex.Escape(text));
          continue;
        }
        string name = inside.Trim().ToUpperInvariant();
        if (name.Length != 1 || name[0] is < 'A' or > 'Z')
          throw new FormatException($"Строка {line}: {{{inside}}} в образце — число обозначается одной латинской буквой: {{N}}.");
        if (!names.Add(name))
          throw new FormatException($"Строка {line}: {{{name}}} в образце дважды.");
        regex.Append($"(?<{name}>{NumberPattern})");
      }
      _pattern = new Regex(regex.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

      foreach (var (text, inside) in Pieces(line, replacement))
      {
        if (inside == null)
        {
          _parts.Add((text, null, null));
          continue;
        }
        var uses = new List<Use>();
        var tokens = new Tokens(inside, uses, line, anyLetter: true);
        if (tokens.AtEnd)
          throw new FormatException($"Строка {line}: пустые {{}} в замене.");
        Value value = ReadValue(tokens);
        if (!tokens.AtEnd)
          throw tokens.Error($"лишнее «{tokens.Peek}» в {{{inside}}}.");
        if (uses.FirstOrDefault(u => u.Address != null && !names.Contains(u.Address)) is { } unknown)
          throw new FormatException($"Строка {line}: {{{unknown.Address}}} нет в образце — в замене только числа образца" +
                                    (names.Count > 0 ? $" ({string.Join(", ", names.Select(n => "{" + n + "}"))})." : "."));
        _parts.Add((null, value, value is ArgumentValue single ? single.Address : null));
      }
    }

    /// <summary>The texts of a pattern or a replacement and the insides of its <c>{…}</c> (the text is empty then).</summary>
    private static List<(string Text, string? Inside)> Pieces(int line, string text)
    {
      var pieces = new List<(string, string?)>();
      int start = 0;
      while (start < text.Length)
      {
        int open = text.IndexOf('{', start);
        if (open < 0)
        {
          pieces.Add((text[start..], null));
          break;
        }
        if (open > start)
          pieces.Add((text[start..open], null));
        int close = text.IndexOf('}', open + 1);
        if (close < 0)
          throw new FormatException($"Строка {line}: {{ без }} в «{text}».");
        pieces.Add(("", text[(open + 1)..close]));
        start = close + 1;
      }
      return pieces;
    }

    public override void Run(Block block)
    {
      if (block.Line == null)
        return;
      block.Line.Text = _pattern.Replace(block.Line.Text, match =>
      {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Group group in match.Groups)
          if (group.Success && group.Name.Length == 1)
            values[group.Name] = group.Value;

        var result = new StringBuilder();
        foreach (var (text, value, asWritten) in _parts)
        {
          if (text != null)
            result.Append(text);
          else if (asWritten != null)
            result.Append(values[asWritten]);
          else if (value!.Compute(values, out _) is { } number && !double.IsNaN(number) && !double.IsInfinity(number))
            result.Append(Math.Round(number, 6).ToString("0.######", CultureInfo.InvariantCulture));
          else
          {
            block.Host.Warning($"Replace: значение не вычислено в «{match.Value}» (деление на 0?), текст не заменён.");
            return match.Value;
          }
        }
        return result.ToString();
      });
    }
  }

  private sealed class Message(string text, bool IsError) : Statement
  {
    public override void Run(Block block)
    {
      if (IsError)
        block.Host.Error(text);
      else
        block.Host.Warning(text);
    }
  }

  private abstract record Condition
  {
    public abstract bool Holds(Block block);
  }

  private sealed record Defined(string Address) : Condition
  {
    public override bool Holds(Block block) => block.Values.ContainsKey(Address);
  }

  /// <summary><c>Contains("текст")</c>: the text of the block has it, in any case of the letters.</summary>
  private sealed record Contains(string Text) : Condition
  {
    public override bool Holds(Block block) =>
      block.Line != null && block.Line.Text.Contains(Text, StringComparison.OrdinalIgnoreCase);
  }

  private sealed record Compare(string Address, string Comparison, double Value) : Condition
  {
    public override bool Holds(Block block)
    {
      if (!block.Values.TryGetValue(Address, out string? text) ||
          !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double actual))
        return false; // not written: no comparison holds

      return Comparison switch
      {
        "=" => actual == Value,
        "<>" => actual != Value,
        "<" => actual < Value,
        ">" => actual > Value,
        "<=" => actual <= Value,
        _ => actual >= Value,
      };
    }
  }

  private sealed record Not(Condition Inner) : Condition
  {
    public override bool Holds(Block block) => !Inner.Holds(block);
  }

  private sealed record And(Condition Left, Condition Right) : Condition
  {
    public override bool Holds(Block block) => Left.Holds(block) && Right.Holds(block);
  }

  private sealed record Or(Condition Left, Condition Right) : Condition
  {
    public override bool Holds(Block block) => Left.Holds(block) || Right.Holds(block);
  }

  /// <summary>The words of the text with their lines: words, numbers, "texts" and the signs ( ) ; , = &lt;&gt; &lt; &gt; &lt;= &gt;=.</summary>
  private sealed class Tokens
  {
    private readonly List<(string Text, int Line)> _items = [];
    private readonly List<Use> _uses;
    /// <summary>Any Latin letter is an address: the numbers of a pattern of Replace (<c>{N}</c>).</summary>
    private readonly bool _anyLetter;
    private int _position;

    /// <param name="text">The text.</param>
    /// <param name="uses">Where the uses of arguments and statements go.</param>
    /// <param name="firstLine">The line of the first line of the text: the inside of <c>{…}</c> of a Replace has the line of the Replace.</param>
    /// <param name="anyLetter">Any Latin letter is an address.</param>
    public Tokens(string text, List<Use> uses, int firstLine = 1, bool anyLetter = false)
    {
      _uses = uses;
      _anyLetter = anyLetter;
      string[] lines = text.Replace("\r\n", "\n").Split('\n');
      for (int number = 1; number <= lines.Length; number++)
        Split(lines[number - 1], firstLine + number - 1);
    }

    /// <summary>Notes a statement at the word just read, for the checks of the command and of the preprocessing.</summary>
    public void Note(string statement) => _uses.Add(new Use(Line(back: true), null, false, null, statement));

    private void Split(string line, int number)
    {
      int i = 0;
      while (i < line.Length)
      {
        char c = line[i];
        if (char.IsWhiteSpace(c))
          i++;
        else if (c == '!')
          break;
        else if (c == '"')
        {
          int end = line.IndexOf('"', i + 1);
          if (end < 0)
            throw new FormatException($"Строка {number}: текст не закрыт кавычкой.");
          _items.Add((line[i..(end + 1)], number));
          i = end + 1;
        }
        else if (c is '<' or '>' or '=')
        {
          string sign = c != '=' && i + 1 < line.Length && (line[i + 1] == '=' || c == '<' && line[i + 1] == '>')
            ? line.Substring(i, 2)
            : c.ToString();
          _items.Add((sign, number));
          i += sign.Length;
        }
        else if (c is '(' or ')' or ';' or ',' or '+' or '*' or '/' || (c == '-' && !StartsNegativeNumber(line, i)))
        {
          _items.Add((c.ToString(), number));
          i++;
        }
        else if (char.IsLetterOrDigit(c) || c is '.' or '-' or '_')
        {
          var word = new StringBuilder();
          word.Append(line[i++]); // a minus here starts a negative number
          while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] is '.' or '_'))
            word.Append(line[i++]);
          _items.Add((word.ToString(), number));
        }
        else
          throw new FormatException($"Строка {number}: непонятный знак «{c}».");
      }
    }

    /// <summary>Whether a minus here starts a negative number (<c>X > -5</c>), not a subtraction (<c>P - 1</c>).</summary>
    private bool StartsNegativeNumber(string line, int i) =>
      i + 1 < line.Length && (char.IsDigit(line[i + 1]) || line[i + 1] == '.') && StartsValue();

    private bool StartsValue() =>
      _items.Count == 0 ||_items[^1].Text is "(" or "+" or "-" or "*" or "/" or "=" or "<" or ">" or "<=" or ">=" or "<>" or ";"
      || string.Equals(_items[^1].Text, "Origin", StringComparison.OrdinalIgnoreCase)
      || string.Equals(_items[^1].Text, "Delay", StringComparison.OrdinalIgnoreCase);

    public bool AtEnd => _position >= _items.Count;

    /// <summary>The line of the word just read.</summary>
    public int LineOfLast => Line(back: true);

    public string Peek => AtEnd ? "" : _items[_position].Text;

    public bool IsNumber => !AtEnd && TryNumber(_items[_position].Text, out _);

    public bool Is(string word) => !AtEnd && string.Equals(_items[_position].Text, word, StringComparison.OrdinalIgnoreCase);

    public bool Accept(string word)
    {
      if (!Is(word))
        return false;
      _position++;
      return true;
    }

    public void Expect(string word, string where)
    {
      if (!Accept(word))
        throw Error(AtEnd ? $"ожидалось {word} {where}, а текст кончился." : $"ожидалось {word} {where}, а не «{Peek}».");
    }

    public string Next(string what)
    {
      if (AtEnd)
        throw Error($"ожидалось {what}, а текст кончился.");
      return _items[_position++].Text;
    }

    public string Address(bool isDwell)
    {
      string word = Next("адрес аргумента (одна буква)").ToUpperInvariant();
      if (_anyLetter)
      {
        if (word.Length != 1 || word[0] is < 'A' or > 'Z')
          throw Error($"«{word}» — не число образца (одна латинская буква: {{N}}).", back: true);
      }
      else if (!CommandArgument.IsValidAddress(word))
        throw Error($"«{word}» — не адрес аргумента (одна латинская буква, кроме G, M, N, O).", back: true);
      _uses.Add(new Use(Line(back: true), word, isDwell, null));
      return word;
    }

    public string Method()
    {
      string name = Next("имя действия (Call CoolantOn)");
      _uses.Add(new Use(Line(back: true), null, false, name));
      return name;
    }

    public double Number()
    {
      string word = Next("число");
      return TryNumber(word, out double value) ? value : throw Error($"«{word}» — не число.", back: true);
    }

    public string Text()
    {
      string word = Next("текст в кавычках");
      return word.Length >= 2 && word[0] == '"' ? word[1..^1] : throw Error("текст пишется в кавычках: \"текст\".", back: true);
    }

    /// <summary>An error at the current word, or at the word just read.</summary>
    public FormatException Error(string message, bool back = false) => new($"Строка {Line(back)}: {message}");

    private int Line(bool back)
    {
      if (_items.Count == 0)
        return 1;
      int index = Math.Clamp(back ? _position - 1 : _position, 0, _items.Count - 1);
      return _items[index].Line;
    }

    private static bool TryNumber(string word, out double value) =>
      double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
  }
}
