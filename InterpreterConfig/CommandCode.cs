using System.Globalization;

namespace InterpreterConfig;

/// <summary>
/// The name of a command as written in a program: an address and an optional value (<c>G43.4</c>, <c>M8</c>, <c>X</c>).
/// </summary>
public static class CommandCode
{
  /// <summary>Makes the name of a command from its address and value: <c>G</c> and <c>43.4</c> give <c>G43.4</c>.</summary>
  public static string Make(string address, double value) =>
    address.ToUpperInvariant() + value.ToString("0.###", CultureInfo.InvariantCulture);

  /// <summary>
  /// Makes the name of the command a register reads: a register with a list of values (<c>G</c> with 0, 1, 2, 3)
  /// reads one command per value, a register without one reads its bare address (<c>X</c>).
  /// </summary>
  public static string OfRegister(string address, bool hasValues, double value) =>
    hasValues ? Make(address, value) : Normalize(address);

  /// <summary>
  /// Normalizes a name read from a file or typed by the user: <c>g01</c> gives <c>G1</c>, <c>G43_4</c> gives
  /// <c>G43.4</c>. An address without a value is returned in upper case.
  /// </summary>
  public static string Normalize(string code)
  {
    string text = code.Trim().ToUpperInvariant().Replace('_', '.');
    int digits = 0;
    while (digits < text.Length && char.IsLetter(text[digits]))
      digits++;

    if (digits == text.Length)
      return text;

    return double.TryParse(text.AsSpan(digits), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
      ? Make(text[..digits], value)
      : text;
  }

  /// <summary>
  /// Words of the macro language and of Fanuc a command word cannot be: the macro runner reads them as statements.
  /// </summary>
  private static readonly HashSet<string> ReservedWords = new(StringComparer.Ordinal)
  {
    "IF", "GOTO", "THEN", "WHILE", "DO", "END", "EQ", "NE", "GT", "GE", "LT", "LE", "AND", "OR", "XOR", "MOD",
    "SIN", "COS", "TAN", "ASIN", "ACOS", "ATAN", "SQRT", "ABS", "ROUND", "FIX", "FUP", "LN", "EXP", "POW", "BIN", "BCD",
    "DPRNT", "BPRNT", "POPEN", "PCLOS",
  };

  /// <summary>
  /// Whether a name is a command word of the machine: two or more Latin letters without a number (<c>WZW</c>), read as
  /// a whole word in the block, like <c>M6</c> on the controls that have it.
  /// </summary>
  public static bool IsWord(string code)
  {
    string text = code.Trim().ToUpperInvariant();
    return text.Length >= 2 && text.All(c => c is >= 'A' and <= 'Z') && !ReservedWords.Contains(text);
  }

  /// <summary>The words of the macro language (<c>IF</c>, <c>GOTO</c>, <c>SIN</c> …), for the hints of the editor.</summary>
  public static IReadOnlyCollection<string> MacroWords => ReservedWords;

  /// <summary>Whether a word is reserved by the macro language (<c>IF</c>, <c>SIN</c> …) and cannot be a command word.</summary>
  public static bool IsReservedWord(string code) => ReservedWords.Contains(code.Trim().ToUpperInvariant());

  /// <summary>Splits a name into its address and value; the value is <c>null</c> for a bare address.</summary>
  public static (string Address, double? Value) Split(string code)
  {
    string text = Normalize(code);
    int digits = 0;
    while (digits < text.Length && char.IsLetter(text[digits]))
      digits++;

    if (digits == text.Length)
      return (text, null);

    // a text that is not a code (G7X, typed by the user) has no value
    return double.TryParse(text.AsSpan(digits), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
      ? (text[..digits], value)
      : (text, null);
  }

  /// <summary>Compares names in program order: by address, then by value (G1 before G10).</summary>
  public static int Compare(string? left, string? right)
  {
    var (leftAddress, leftValue) = Split(left ?? "");
    var (rightAddress, rightValue) = Split(right ?? "");
    int byAddress = string.CompareOrdinal(leftAddress, rightAddress);
    return byAddress != 0 ? byAddress : Nullable.Compare(leftValue, rightValue);
  }
}
