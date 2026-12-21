using System.Runtime.InteropServices;
using System.Text;

namespace STNCInterpreter
{
  /// <summary>
  /// Class for working with INI files, using functions from kernel32.dll.
  /// Allows reading and writing strings to an INI file.
  /// </summary>
  public unsafe partial class IniFile : IDisposable
  {
    /// <summary>
    /// Full path to the INI file.
    /// </summary>
    private readonly string _iniFilePath;

    /// <summary>
    /// Maximum buffer size for reading strings from the INI file.
    /// </summary>
    private const int MaxBufferSize = 1024;
    /// <summary>
    /// Default buffer size for reading strings from the INI file.
    /// </summary>
    private const int DefaultBufferSize = 1024;

    /// <summary>
    /// Flag indicating whether the object has already been disposed
    /// </summary>
    private bool _isDisposed;
    /// <summary>
    /// Defines an array of separator characters for parsing strings containing null characters.
    /// </summary>
    private static readonly char[] separator = ['\0'];

    /// <summary>
    /// Writes a string to the specified section and key in the INI file.
    /// </summary>
    /// <param name="section">Section name.</param>
    /// <param name="key">Key name.</param>
    /// <param name="value">Value to write.</param>
    /// <param name="filePath">Full path to the INI file.</param>
    /// <returns>Non-zero value if writing was successful, otherwise zero.</returns>
    [LibraryImport("kernel32", EntryPoint = "WritePrivateProfileStringW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int WritePrivateProfileString(string section, string key, string value, string filePath);

    /// <summary>
    /// Gets a string from the specified section and key in the INI file.
    /// </summary>
    /// <param name="section">Section name.</param>
    /// <param name="key">Key name.</param>
    /// <param name="defaultValue">Default value if the key is not found.</param>
    /// <param name="returnBuffer">Buffer to store the read string.</param>
    /// <param name="size">Size of the <paramref name="returnBuffer"/> buffer in characters.</param>
    /// <param name="filePath">Full path to the INI file.</param>
    /// <returns>Number of characters copied to the buffer, not including the terminating null character. 0 if the key is not found.</returns>
    [LibraryImport("kernel32", EntryPoint = "GetPrivateProfileStringW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int GetPrivateProfileString(string section, string key, string defaultValue, byte* returnBuffer, int size, string filePath);

    /// <summary>
    /// Imports the Windows API function to get all sections of an INI file
    /// </summary>
    /// <param name="returnedString">Buffer for returned value</param>
    /// <param name="bufferSize">Buffer size</param>
    /// <param name="filePath">Path to INI file</param>
    /// <returns>Number of characters copied</returns>
    [LibraryImport("kernel32", EntryPoint = "GetPrivateProfileSectionNamesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetPrivateProfileSectionNames(byte* returnBuffer, int bufferSize, string filePath);

    /// <summary>
    /// Initializes a new instance of the IniFile class with the specified path to the INI file.
    /// </summary>
    /// <param name="iniPath">Full path to the INI file.</param>
    /// <exception cref="ArgumentException">If the path to the file is empty or null.</exception>
    public IniFile(string iniPath)
    {
      if (string.IsNullOrEmpty(iniPath))
        throw new ArgumentNullException(nameof(iniPath), "Path to INI file cannot be null or empty.");

      _iniFilePath = iniPath;

      // Check if the file exists
      if (!File.Exists(_iniFilePath))
      {
        // Create directories if they don't exist
        string directory = Path.GetDirectoryName(_iniFilePath);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
          Directory.CreateDirectory(directory);

        // Create an empty file
        using (File.Create(_iniFilePath)) { }
      }
    }
    /// <summary>
    /// Checks if the object has been disposed
    /// </summary>
    /// <exception cref="ObjectDisposedException">Thrown if the object has been disposed</exception>
    private void ThrowIfDisposed()
    {
      if (_isDisposed)
        throw new ObjectDisposedException(GetType().Name, "Object has been disposed");
    }

    /// <summary>
    /// Releases resources
    /// </summary>
    public void Dispose()
    {
      if (!_isDisposed)
      {
        // Release resources if they exist
        _isDisposed = true;
        GC.SuppressFinalize(this);
      }
    }

    /// <summary>
    /// Destructor
    /// </summary>
    ~IniFile()
    {
      Dispose();
    }

    /// <summary>
    /// Reads a string value from the specified section and key of the INI file.
    /// </summary>
    /// <param name="section">INI file section.</param>
    /// <param name="key">Key to read.</param>
    /// <param name="defaultValue">Default value returned if the key is not found.</param>
    /// <returns>String value from the INI file or <paramref name="defaultValue"/> if the key is not found.</returns>
    public string ReadString(string section, string key, string defaultValue = "")
    {
      ThrowIfDisposed();

      if (string.IsNullOrEmpty(section))
        throw new ArgumentNullException(nameof(section), "Section cannot be empty");

      if (string.IsNullOrEmpty(key))
        throw new ArgumentNullException(nameof(key), "Key cannot be empty");

      try
      {
        unsafe
        {
          byte[] buffer = new byte[DefaultBufferSize * 2]; // *2 for Unicode
          fixed (byte* pBuffer = buffer)
          {
            int result = GetPrivateProfileString(section, key, defaultValue, pBuffer, buffer.Length / 2, _iniFilePath);
            return Encoding.Unicode.GetString(buffer, 0, result * 2).TrimEnd('\0');
          }
        }
      }
      catch (FileNotFoundException ex)
      {
        // Handle case when the file is not found
        throw new FileNotFoundException($"Error: INI file not found at path: {_iniFilePath}", ex);
      }
      catch (DirectoryNotFoundException ex)
      {
        // Handle case when the directory is not found
        throw new DirectoryNotFoundException($"Error: Directory for INI file not found at path: {_iniFilePath}", ex);
      }
      catch (UnauthorizedAccessException ex)
      {
        // Handle file access error
        throw new UnauthorizedAccessException($"Error: No access to INI file at path: {_iniFilePath}", ex);
      }
      catch (MarshalDirectiveException ex)
      {
        // Handle marshaling error
        throw new InvalidOperationException($"Marshaling error when working with INI file: {_iniFilePath}", ex);
      }
      catch (COMException ex)
      {
        // Handle COM errors
        throw new COMException($"COM error when working with INI file: {_iniFilePath}", ex);
      }
      catch (ArgumentOutOfRangeException ex)
      {
        // Handle case when argument is out of range
        throw new ArgumentOutOfRangeException($"Error: Argument out of valid range. Check parameters: {section}, {key}, {defaultValue}", ex);
      }
      catch (IOException ex)
      {
        // Handle I/O errors
        throw new IOException($"I/O error when working with INI file: {_iniFilePath}", ex);
      }
      catch (Exception ex)
      {
        // Handle any other file system related exceptions
        throw new Exception($"Unexpected error when reading INI file: {_iniFilePath}", ex);
      }
    }

    /// <summary>
    /// Reads an integer value from the INI file
    /// </summary>
    /// <param name="section">INI file section</param>
    /// <param name="key">Parameter key</param>
    /// <param name="defaultValue">Default value</param>
    /// <returns>Read value or default value</returns>
    public int ReadInteger(string section, string key, int defaultValue = 0)
    {
      string value = ReadString(section, key, defaultValue.ToString());
      return int.TryParse(value, out int result) ? result : defaultValue;
    }

    /// <summary>
    /// Reads a boolean value from the INI file
    /// </summary>
    /// <param name="section">INI file section</param>
    /// <param name="key">Parameter key</param>
    /// <param name="defaultValue">Default value</param>
    /// <returns>Read value or default value</returns>
    public bool ReadBoolean(string section, string key, bool defaultValue = false)
    {
      string value = ReadString(section, key, defaultValue.ToString()).ToLowerInvariant();

      if (bool.TryParse(value, out bool result))
        return result;

      // Additional check for numeric and text values
      if (value == "1" || value == "yes" || value == "true")
        return true;
      if (value == "0" || value == "no" || value == "false")
        return false;

      return defaultValue;
    }

    /// <summary>
    /// Writes a string to the INI file.
    /// </summary>
    /// <param name="section">INI file section.</param>
    /// <param name="key">Key to which the value is written.</param>
    /// <param name="value">Value to write.</param>
    public int WriteString(string section, string key, string value)
    {
      ThrowIfDisposed();

      if (string.IsNullOrEmpty(section))
        throw new ArgumentNullException(nameof(section), "Section cannot be empty");

      if (string.IsNullOrEmpty(key))
        throw new ArgumentNullException(nameof(key), "Key cannot be empty");

      try
      {
        int result = WritePrivateProfileString(section, key, value, _iniFilePath);
        return result;
      }
      catch (FileNotFoundException ex)
      {
        // Handle case when the file is not found
        throw new FileNotFoundException($"Error: INI file not found at path: {_iniFilePath}", ex);
      }
      catch (DirectoryNotFoundException ex)
      {
        // Handle case when the directory is not found
        throw new DirectoryNotFoundException($"Error: Directory for writing INI file not found at path: {_iniFilePath}", ex);
      }
      catch (UnauthorizedAccessException ex)
      {
        // Handle file access error
        throw new UnauthorizedAccessException($"Error: No write access to INI file at path: {_iniFilePath}", ex);
      }
      catch (COMException ex)
      {
        // Handle COM errors
        throw new COMException($"COM error when working with INI file: {_iniFilePath}", ex);
      }
      catch (ArgumentOutOfRangeException ex)
      {
        // Handle case when argument is out of range
        throw new ArgumentOutOfRangeException($"Error: Argument out of valid range. Check parameters: {section}, {key}, {value}", ex);
      }
      catch (IOException ex)
      {
        // Handle I/O errors
        throw new IOException($"I/O error when writing to INI file: {_iniFilePath}", ex);
      }
      catch (Exception ex)
      {
        // Handle any other file system related exceptions
        throw new Exception($"Unexpected error when writing to INI file: {_iniFilePath}", ex);
      }
    }

    /// <summary>
    /// Writes an integer value to the INI file
    /// </summary>
    /// <param name="section">INI file section</param>
    /// <param name="key">Parameter key</param>
    /// <param name="value">Value to write</param>
    public bool WriteInteger(string section, string key, int value)
    {
      return WriteString(section, key, value.ToString()) != 0;
    }

    /// <summary>
    /// Writes a boolean value to the INI file
    /// </summary>
    /// <param name="section">INI file section</param>
    /// <param name="key">Parameter key</param>
    /// <param name="value">Value to write</param>
    public bool WriteBoolean(string section, string key, bool value)
    {
      return WriteString(section, key, value ? "1" : "0") != 0;
    }

    /// <summary>
    /// Gets all sections of the INI file
    /// </summary>
    /// <returns>Array of section names</returns>
    public string[] GetSections()
    {
      ThrowIfDisposed();

      unsafe
      {
        byte[] buffer = new byte[MaxBufferSize * 2]; // *2 for Unicode
        fixed (byte* pBuffer = buffer)
        {
          int result = GetPrivateProfileSectionNames(pBuffer, buffer.Length / 2, _iniFilePath);
          string sections = Encoding.Unicode.GetString(buffer, 0, result * 2);
          return sections.Split(separator, StringSplitOptions.RemoveEmptyEntries);
        }
      }
    }

    /// <summary>
    /// Deletes a section from the INI file
    /// </summary>
    /// <param name="section">INI file section</param>
    /// <returns><c>True</c> on successful deletion, otherwise <c>false</c></returns>
    public bool DeleteSection(string section)
    {
      ThrowIfDisposed();

      if (string.IsNullOrEmpty(section))
        throw new ArgumentNullException(nameof(section), "Section cannot be empty");

      return WriteString(section, null, null) != 0;
    }

    /// <summary>
    /// Deletes a key from an INI file section
    /// </summary>
    /// <param name="section">INI file section</param>
    /// <param name="key">Parameter key</param>
    /// <returns><c>True</c> on successful deletion, otherwise <c>false</c></returns>
    public bool DeleteKey(string section, string key)
    {
      ThrowIfDisposed();

      if (string.IsNullOrEmpty(section))
        throw new ArgumentNullException(nameof(section), "Section cannot be empty");

      if (string.IsNullOrEmpty(key))
        throw new ArgumentNullException(nameof(key), "Key cannot be empty");

      return WriteString(section, key, null) != 0;
    }

    /// <summary>
    /// Checks if a section exists in the INI file
    /// </summary>
    /// <param name="section">INI file section</param>
    /// <returns><c>True</c> if the section exists, otherwise <c>false</c></returns>
    public bool SectionExists(string section)
    {
      return Array.IndexOf(GetSections(), section) >= 0;
    }

    /// <summary>
    /// Checks if a key exists in a section of the INI file
    /// </summary>
    /// <param name="section">INI file section</param>
    /// <param name="key">Parameter key</param>
    /// <returns><c>True</c> if the key exists, otherwise <c>false</c></returns>
    public bool KeyExists(string section, string key)
    {
      ThrowIfDisposed();

      if (string.IsNullOrEmpty(section))
        throw new ArgumentNullException(nameof(section), "Section cannot be empty");

      if (string.IsNullOrEmpty(key))
        throw new ArgumentNullException(nameof(key), "Key cannot be empty");

      return !string.IsNullOrEmpty(ReadString(section, key));
    }
  }
}
