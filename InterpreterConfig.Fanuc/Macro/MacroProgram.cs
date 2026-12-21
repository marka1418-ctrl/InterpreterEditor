#nullable enable
using System.Text;

namespace InterpreterConfig.Fanuc.Macro;

/// <summary>A program of the control: its name and lines, as read from a file or from the NC program.</summary>
public sealed class MacroProgram
{
  /// <summary>The name a call finds it by: <c>O9010</c> (no leading zeros), <c>TOOLCHANGE</c>, empty for a main program without a number.</summary>
  public string Name { get; }

  /// <summary>Where it was read from: a file path, or empty for the NC program.</summary>
  public string Source { get; }

  /// <summary>The comment of the line with the number: <c>(СВЕРЛЕНИЕ)</c> of <c>O9010 (СВЕРЛЕНИЕ)</c>.</summary>
  public string Title { get; }

  /// <summary>The lines of the program, without the line of its number.</summary>
  public IReadOnlyList<string> Lines { get; }

  /// <summary>Number of the first of <see cref="Lines"/> in its file, from 1.</summary>
  public int FirstLine { get; }

  internal MacroProgram(string name, string source, string title, IReadOnlyList<string> lines, int firstLine)
  {
    Name = name;
    Source = source;
    Title = title;
    Lines = lines;
    FirstLine = firstLine;
  }

  /// <summary>The name of a program number as calls give it: 9010 is <c>O9010</c>.</summary>
  public static string NameOf(int number) => "O" + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

  /// <summary>A program name as typed: <c>9010</c>, <c>o09010</c> are <c>O9010</c>; <c>ToolChange</c> is <c>TOOLCHANGE</c>.</summary>
  public static string NormalizeName(string name)
  {
    string text = name.Trim().ToUpperInvariant();
    string digits = text.StartsWith('O') ? text[1..] : text;
    return digits.Length > 0 && digits.All(char.IsAsciiDigit) && int.TryParse(digits, out int number) ? NameOf(number) : text;
  }

  /// <summary>
  /// The programs of a text as the control punches them: one or several, each from its <c>O</c> number (or
  /// <c>:</c> number) to the next one; <c>%</c> lines are skipped. Lines before the first number are a program named
  /// <paramref name="unnamed"/> (the file name for a file, empty for the NC program).
  /// </summary>
  /// <param name="preprocess">The preprocessing of blocks, applied to every line of a program (not to the line of its number).</param>
  public static List<MacroProgram> Split(string text, string source, string unnamed, Func<string, string>? preprocess = null)
  {
    string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    var programs = new List<MacroProgram>();
    string name = unnamed, title = "";
    int first = 1;
    var body = new List<string>();

    void Flush()
    {
      if (body.Count > 0 && (name != unnamed || body.Any(l => l.Trim().Length > 0)))
        programs.Add(new MacroProgram(name, source, title, body.ToArray(), first));
      body.Clear();
    }

    for (int i = 0; i < lines.Length; i++)
    {
      string line = lines[i];
      if (line.Trim().StartsWith('%'))
      {
        Flush();
        name = unnamed;
        title = "";
        first = i + 2;
        continue;
      }
      if (NumberOf(line) is { } number)
      {
        Flush();
        name = NameOf(number.Number);
        title = number.Title;
        first = i + 2;
        continue;
      }
      body.Add(preprocess == null ? line : preprocess(line));
    }
    Flush();
    return programs;
  }

  /// <summary>The number a line starts with (<c>O0081 (CYCLE)</c>, <c>:81</c>) and the comment after it, or <c>null</c>.</summary>
  internal static (int Number, string Title)? NumberOf(string line)
  {
    string text = line.TrimStart();
    if (text.Length < 2 || char.ToUpperInvariant(text[0]) is not 'O' and not ':' || !char.IsAsciiDigit(text[1]))
      return null;
    int end = 1;
    while (end < text.Length && char.IsAsciiDigit(text[end]))
      end++;
    if (end < text.Length && char.IsAsciiLetter(text[end]))
      return null; // not a number: O1A…
    if (!int.TryParse(text.AsSpan(1, end - 1), out int number))
      return null;
    string rest = text[end..].Trim();
    string title = rest.StartsWith('(') ? rest.Trim('(', ')', ' ') : "";
    return (number, title);
  }

  /// <summary>
  /// Reads a file punched by the control: UTF-8, otherwise one byte a character. <c>null</c> for a file that is not
  /// a text (a NUL character).
  /// </summary>
  public static string? ReadText(string path)
  {
    byte[] bytes = File.ReadAllBytes(path);
    if (Array.IndexOf(bytes, (byte)0) >= 0)
      return null;
    try
    {
      return new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿');
    }
    catch (DecoderFallbackException)
    {
      return Encoding.Latin1.GetString(bytes);
    }
  }
}

/// <summary>
/// The programs of a folder: every file in it and its subfolders, whatever its name, may hold one program or many.
/// </summary>
public sealed class MacroLibrary
{
  /// <summary>Name of the folder of the programs next to the interpreter; never changes.</summary>
  public const string FolderName = "Programs";

  /// <summary>Larger files are not programs of a control.</summary>
  private const long MaxFileSize = 16 * 1024 * 1024;

  private readonly Dictionary<string, MacroProgram> _programs = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>Programs by name.</summary>
  public IReadOnlyDictionary<string, MacroProgram> Programs => _programs;

  /// <summary>What is wrong with the folder: a program in two files, a file that is not a text.</summary>
  public List<string> Problems { get; } = [];

  public static MacroLibrary Empty { get; } = new();

  /// <summary>How many lines the preprocessing of blocks changed.</summary>
  public int PreprocessedLines { get; private set; }

  /// <summary>The preprocessing of blocks that counts the lines it changes in <see cref="PreprocessedLines"/>.</summary>
  private Func<string, string>? Counting(Func<string, string>? preprocess) => preprocess == null
    ? null
    : line =>
    {
      string result = preprocess(line);
      if (!string.Equals(result, line, StringComparison.Ordinal))
        PreprocessedLines++;
      return result;
    };

  /// <summary>The folder of the programs of an interpreter (<c>…\Programs</c> next to its <c>.snci</c> or DLL).</summary>
  public static string FolderFor(string interpreterPath) =>
    Path.Combine(Path.GetDirectoryName(Path.GetFullPath(interpreterPath)) ?? "", FolderName);

  public static MacroLibrary Load(string folder, Func<string, string>? preprocess = null)
  {
    var library = new MacroLibrary();
    Func<string, string>? counting = library.Counting(preprocess);
    if (!Directory.Exists(folder))
      return library;

    foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
    {
      string relative = Path.GetRelativePath(folder, file);
      try
      {
        if (new FileInfo(file).Length > MaxFileSize || MacroProgram.ReadText(file) is not { } text)
        {
          library.Problems.Add($"{relative}: не текстовый файл, пропущен.");
          continue;
        }
        foreach (MacroProgram program in MacroProgram.Split(text, file, Path.GetFileNameWithoutExtension(file).ToUpperInvariant(), counting))
          library.Add(program, relative, folder);
      }
      catch (IOException e)
      {
        library.Problems.Add($"{relative}: не читается ({e.Message}).");
      }
      catch (UnauthorizedAccessException e)
      {
        library.Problems.Add($"{relative}: нет доступа ({e.Message}).");
      }
    }
    return library;
  }

  /// <summary>The programs of a text: the NC program with its subprograms.</summary>
  public static MacroLibrary FromText(string text, string source = "", Func<string, string>? preprocess = null)
  {
    var library = new MacroLibrary();
    foreach (MacroProgram program in MacroProgram.Split(text, source, "", library.Counting(preprocess)))
      library.Add(program, "УП", "");
    return library;
  }

  public MacroProgram? Find(string name) => _programs.GetValueOrDefault(name);

  /// <summary>The first program of the text or the folder: the main program of an NC program.</summary>
  public MacroProgram? First { get; private set; }

  private void Add(MacroProgram program, string where, string folder)
  {
    First ??= program;
    if (_programs.TryGetValue(program.Name, out MacroProgram? first))
    {
      string firstWhere = folder.Length > 0 ? Path.GetRelativePath(folder, first.Source) : where;
      Problems.Add($"{DisplayName(program)} есть и в {firstWhere}, и в {where}: выполняется из {firstWhere}.");
      return;
    }
    _programs.Add(program.Name, program);
  }

  private static string DisplayName(MacroProgram program) => program.Name.Length > 0 ? program.Name : "Программа без номера";
}
