#nullable enable
using System.Globalization;

namespace InterpreterConfig.Fanuc.Macro;

/// <summary>Reads and writes the variables of the program (<c>#1</c>, <c>#100</c>, <c>#4003</c>).</summary>
internal interface IMacroVariables
{
  /// <summary>The value; <c>null</c> is a vacant variable (<c>#0</c>, a local variable not given).</summary>
  double? Get(int number);
}

/// <summary>
/// An expression of the Fanuc macro language. From the lowest priority: comparison <c>EQ NE GT GE LT LE</c> (1 is
/// true, 0 is false); <c>+ - OR XOR</c>; <c>* / AND MOD</c>; a sign; a number, <c>#…</c>, <c>[…]</c>, a function.
/// A vacant variable is 0 in arithmetic and differs from 0 only in <c>EQ</c> and <c>NE</c>.
/// </summary>
internal sealed class MacroExpression(MacroScanner scanner, IMacroVariables variables)
{
  private static readonly string[] Comparisons = ["EQ", "NE", "GE", "GT", "LE", "LT"];

  private static double Rad(double degrees) => degrees * Math.PI / 180;
  private static double Deg(double radians) => radians * 180 / Math.PI;

  /// <summary>Functions of one argument; the angles are in degrees.</summary>
  private static readonly Dictionary<string, Func<double, double>> Functions = new(StringComparer.Ordinal)
  {
    ["SIN"] = x => Math.Sin(Rad(x)),
    ["COS"] = x => Math.Cos(Rad(x)),
    ["TAN"] = x => Math.Tan(Rad(x)),
    ["ASIN"] = x => Math.Abs(x) <= 1 ? Deg(Math.Asin(x)) : throw new MacroLineException($"ASIN[{Format(x)}]: аргумент вне −1…1."),
    ["ACOS"] = x => Math.Abs(x) <= 1 ? Deg(Math.Acos(x)) : throw new MacroLineException($"ACOS[{Format(x)}]: аргумент вне −1…1."),
    ["SQRT"] = Sqrt,
    ["SQR"] = Sqrt,
    ["ABS"] = Math.Abs,
    ["ROUND"] = x => Math.Round(x, MidpointRounding.AwayFromZero),
    ["RND"] = x => Math.Round(x, MidpointRounding.AwayFromZero),
    ["FIX"] = Math.Truncate,                                          // drops the fraction: FIX[-1.5] = -1
    ["FUP"] = x => x >= 0 ? Math.Ceiling(x) : Math.Floor(x),          // raises the fraction: FUP[-1.2] = -2
    ["LN"] = x => x > 0 ? Math.Log(x) : throw new MacroLineException($"LN[{Format(x)}]: аргумент должен быть больше 0."),
    ["EXP"] = Math.Exp,
    ["BIN"] = FromBcd,
    ["BCD"] = ToBcd,
  };

  /// <summary>Whether the letters are a word of the expressions, not an address.</summary>
  public static bool IsWord(string letters) =>
    Functions.ContainsKey(letters) || letters is "ATAN" or "POW" or "OR" or "XOR" or "AND" or "MOD" || Comparisons.Contains(letters);

  /// <summary>A whole expression; a lone variable keeps its vacant value.</summary>
  public double? Read()
  {
    double? left = Sum();
    foreach (string op in Comparisons)
    {
      if (!scanner.AcceptWord(op))
        continue;
      double? right = Sum();
      bool result = op switch
      {
        "EQ" => left == right,                  // vacant EQ 0 is false
        "NE" => left != right,
        "GE" => (left ?? 0) >= (right ?? 0),
        "GT" => (left ?? 0) > (right ?? 0),
        "LE" => (left ?? 0) <= (right ?? 0),
        _ => (left ?? 0) < (right ?? 0),
      };
      return result ? 1 : 0;
    }
    return left;
  }

  /// <summary>An expression that must give a number: vacant is 0.</summary>
  public double ReadNumber() => Read() ?? 0;

  private double? Sum()
  {
    double? value = Product();
    while (true)
    {
      if (scanner.Accept('+'))
        value = (value ?? 0) + (Product() ?? 0);
      else if (scanner.Accept('-'))
        value = (value ?? 0) - (Product() ?? 0);
      else if (scanner.AcceptWord("OR"))
        value = ToInteger(value) | ToInteger(Product());
      else if (scanner.AcceptWord("XOR"))
        value = ToInteger(value) ^ ToInteger(Product());
      else
        return value;
    }
  }

  private double? Product()
  {
    double? value = Unary();
    while (true)
    {
      if (scanner.Accept('*'))
        value = (value ?? 0) * (Unary() ?? 0);
      else if (scanner.Accept('/'))
      {
        double divisor = Unary() ?? 0;
        if (divisor == 0)
          throw new MacroLineException("деление на ноль.");
        value = (value ?? 0) / divisor;
      }
      else if (scanner.AcceptWord("AND"))
        value = ToInteger(value) & ToInteger(Unary());
      else if (scanner.AcceptWord("MOD"))
      {
        double divisor = Unary() ?? 0;
        if (divisor == 0)
          throw new MacroLineException("деление на ноль в MOD.");
        value = (value ?? 0) % divisor;
      }
      else
        return value;
    }
  }

  private double? Unary()
  {
    if (scanner.Accept('-'))
      return -(Unary() ?? 0);
    if (scanner.Accept('+'))
      return Unary() ?? 0;
    return Primary();
  }

  private double? Primary()
  {
    scanner.SkipSpaces();
    if (scanner.AtNumber)
      return MacroScanner.ParseNumber(scanner.ReadNumberText());
    if (scanner.Accept('#'))
      return variables.Get(ReadVariableNumber());
    if (scanner.Accept('['))
      return Bracketed();

    string name = scanner.PeekLetters();
    if (name.Length == 0)
      throw new MacroLineException(scanner.AtEnd ? "выражение не закончено." : $"в выражении неожиданный символ «{scanner.Current}».");
    scanner.Position += name.Length;
    if (!scanner.Accept('['))
      throw new MacroLineException($"после {name} нужна скобка «[».");

    if (name == "ATAN")
    {
      double y = ReadNumber();
      double? x = null;
      if (scanner.Accept(','))
        x = ReadNumber();
      Close();
      if (x == null && scanner.Text.AsSpan(scanner.Position).TrimStart().StartsWith("/["))
      {
        scanner.Accept('/');
        scanner.Accept('[');
        x = ReadNumber();
        Close();
      }
      if (x == null)
        return Deg(Math.Atan(y));
      double angle = Deg(Math.Atan2(y, x.Value));
      return angle < 0 ? angle + 360 : angle; // 0…360 as the control gives it
    }
    if (name == "POW")
    {
      double x = ReadNumber();
      if (!scanner.Accept(','))
        throw new MacroLineException("POW[a,b]: нужно два аргумента.");
      double y = ReadNumber();
      Close();
      return Math.Pow(x, y);
    }
    if (!Functions.TryGetValue(name, out var function))
      throw new MacroLineException($"неизвестная функция {name}.");
    double argument = ReadNumber();
    Close();
    return function(argument);
  }

  /// <summary>The number of a variable after <c>#</c>: <c>#12</c>, <c>#[#1+100]</c>.</summary>
  public int ReadVariableNumber()
  {
    double number;
    if (scanner.Accept('['))
      number = Bracketed() ?? 0;
    else if (scanner.AtNumber)
      number = MacroScanner.ParseNumber(scanner.ReadNumberText());
    else
      throw new MacroLineException("после # нужен номер переменной.");
    double rounded = Math.Round(number);
    if (Math.Abs(number - rounded) > 1e-9 || rounded < 0 || rounded > int.MaxValue)
      throw new MacroLineException($"номер переменной #{Format(number)} должен быть целым неотрицательным.");
    return (int)rounded;
  }

  private double? Bracketed()
  {
    double? value = Read();
    Close();
    return value;
  }

  private void Close()
  {
    if (!scanner.Accept(']'))
      throw new MacroLineException("не закрыта скобка «]».");
  }

  private static double Sqrt(double x) =>
    x >= 0 ? Math.Sqrt(x) : throw new MacroLineException($"корень из отрицательного числа SQRT[{Format(x)}].");

  private static long ToInteger(double? value)
  {
    double v = value ?? 0, rounded = Math.Round(v);
    if (Math.Abs(v - rounded) > 1e-9)
      throw new MacroLineException($"логическая операция с дробным числом {Format(v)}.");
    return (long)rounded;
  }

  private static double FromBcd(double value)
  {
    long bcd = (long)value, result = 0, factor = 1;
    while (bcd > 0)
    {
      long digit = bcd & 0xF;
      if (digit > 9)
        throw new MacroLineException($"BIN[{Format(value)}]: число не в двоично-десятичном коде.");
      result += digit * factor;
      factor *= 10;
      bcd >>= 4;
    }
    return result;
  }

  private static double ToBcd(double value)
  {
    if (value < 0 || value != Math.Floor(value))
      throw new MacroLineException($"BCD[{Format(value)}]: нужно целое неотрицательное число.");
    long number = (long)value, result = 0;
    for (int shift = 0; number > 0; shift += 4, number /= 10)
      result |= (number % 10) << shift;
    return result;
  }

  /// <summary>A value of an axis word: always with a point, at most 6 digits after it.</summary>
  public static string Format(double value)
  {
    double rounded = Math.Round(value, 6);
    if (rounded == 0)
      rounded = 0; // no "-0."
    string text = rounded.ToString("0.######", CultureInfo.InvariantCulture);
    return text.Contains('.') ? text : text + ".";
  }
}
