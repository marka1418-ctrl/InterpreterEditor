using System.IO;
using System.Text.Json;

namespace InterpreterEditor;

/// <summary>Settings of the editor kept between sessions in the user's application data.</summary>
public sealed class EditorSettings
{
  private static readonly string FilePath = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "InterpreterEditor", "settings.json");

  /// <summary>The <c>.snci</c> file opened last.</summary>
  public string? LastSnci { get; set; }

  /// <summary>The program the logic files are opened in; <c>null</c> for Notepad.</summary>
  public string? LogicEditor { get; set; }

  /// <summary>Reads the settings; a missing or damaged file gives empty settings.</summary>
  public static EditorSettings Load()
  {
    try
    {
      return File.Exists(FilePath) ? JsonSerializer.Deserialize<EditorSettings>(File.ReadAllText(FilePath)) ?? new() : new();
    }
    catch (JsonException)
    {
      return new();
    }
  }

  /// <summary>Writes the settings.</summary>
  public void Save()
  {
    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
    File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
  }
}
