#nullable enable
using System.Globalization;

namespace InterpreterConfig.Fanuc.Macro;

/// <summary>Reads the code of a block (upper case, without comments) character by character.</summary>
internal sealed class MacroScanner(string text)
{
  public string Text { get; } = text;
  public int Position { get; set; }

  public bool AtEnd => Position >= Text.Length;
  public char Current => AtEnd ? '\0' : Text[Position];
  public char Next => Position + 1 < Text.Length ? Text[Position + 1] : '\0';

  public void SkipSpaces()
  {
    while (!AtEnd && Text[Position] is ' ' or '\t')
      Position++;
  }

  /// <summary>Skips spaces; the letters from here, without moving (<c>GOTO</c> of <c>GOTO15</c>, <c>NE</c> of <c>NE#19</c>).</summary>
  public string PeekLetters()
  {
    SkipSpaces();
    int end = Position;
    while (end < Text.Length && char.IsAsciiLetter(Text[end]))
      end++;
    return Text[Position..end];
  }

  /// <summary>Skips spaces and the word if the letters here are exactly it: <c>EQ</c> in <c>#1EQ5</c>, not in <c>EQU</c>.</summary>
  public bool AcceptWord(string word)
  {
    if (PeekLetters() != word)
      return false;
    Position += word.Length;
    return true;
  }

  /// <summary>Skips spaces and the character if it is there.</summary>
  public bool Accept(char c)
  {
    SkipSpaces();
    if (Current != c)
      return false;
    Position++;
    return true;
  }

  /// <summary>Whether an unsigned number starts here: a digit, or a point and a digit.</summary>
  public bool AtNumber => char.IsAsciiDigit(Current) || (Current == '.' && char.IsAsciiDigit(Next));

  /// <summary>An unsigned number as written: <c>10</c>, <c>10.</c>, <c>.5</c>.</summary>
  public string ReadNumberText()
  {
    int start = Position;
    while (!AtEnd && (char.IsAsciiDigit(Text[Position]) || Text[Position] == '.'))
      Position++;
    return Text[start..Position];
  }

  public static double ParseNumber(string text) =>
    double.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
}
