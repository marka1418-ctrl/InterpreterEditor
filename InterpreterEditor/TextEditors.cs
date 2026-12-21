using System.Diagnostics;
using System.IO;

namespace InterpreterEditor;

/// <summary>A text editor found on the computer.</summary>
public sealed record TextEditor(string Name, string Path);

/// <summary>The text editors the logic files can be opened in.</summary>
public static class TextEditors
{
  /// <summary>Text editors installed in their usual places.</summary>
  public static IReadOnlyList<TextEditor> Installed()
  {
    string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    string programsX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    var candidates = new (string Name, string Path)[]
    {
      ("Блокнот", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe")),
      ("Notepad++", Path.Combine(programs, "Notepad++", "notepad++.exe")),
      ("Notepad++", Path.Combine(programsX86, "Notepad++", "notepad++.exe")),
      ("Visual Studio Code", Path.Combine(local, "Programs", "Microsoft VS Code", "Code.exe")),
      ("Visual Studio Code", Path.Combine(programs, "Microsoft VS Code", "Code.exe")),
      ("Sublime Text", Path.Combine(programs, "Sublime Text", "sublime_text.exe")),
      ("Sublime Text", Path.Combine(programs, "Sublime Text 3", "sublime_text.exe")),
      ("AkelPad", Path.Combine(programs, "AkelPad", "AkelPad.exe")),
      ("AkelPad", Path.Combine(programsX86, "AkelPad", "AkelPad.exe")),
    };

    return candidates
      .Where(c => File.Exists(c.Path))
      .GroupBy(c => c.Name)
      .Select(g => new TextEditor(g.Key, g.First().Path))
      .ToList();
  }

  /// <summary>The name of an editor: the description of the program, otherwise the file name.</summary>
  public static string NameOf(string path)
  {
    if (Installed().FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)) is { } known)
      return known.Name;

    string? description = FileVersionInfo.GetVersionInfo(path).FileDescription;
    return string.IsNullOrWhiteSpace(description) ? Path.GetFileNameWithoutExtension(path) : description.Trim();
  }

  /// <summary>Opens a file in another program.</summary>
  public static void Open(string editor, string file) =>
    Process.Start(new ProcessStartInfo(editor, $"\"{file}\"") { UseShellExecute = false });
}
