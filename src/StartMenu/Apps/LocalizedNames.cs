using System.Runtime.InteropServices;

namespace Doorstep.Apps;

/// <summary>
/// The names Windows shows for files and folders in the Start Menu folders where those differ from
/// the ones on disk: "Magnify.lnk" is "Magnifier", or "Bildschirmlupe" on a German Windows. They're
/// in each folder's desktop.ini, mostly as references to a text in a Windows file.
/// </summary>
internal sealed partial class LocalizedNames
{
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);

    private LocalizedNames() { }

    /// <summary>The folder's own name; null if it's the one on disk.</summary>
    public string? Folder { get; private set; }

    /// <summary>The name shown for a file in the folder.</summary>
    public string Of(string fileName) => _files.TryGetValue(fileName, out string? name) ? name : Path.GetFileNameWithoutExtension(fileName);

    public static LocalizedNames Read(string directory)
    {
        var names = new LocalizedNames();
        try
        {
            string ini = Path.Combine(directory, "desktop.ini");
            if (File.Exists(ini))
                names.Parse(File.ReadLines(ini), Resolve);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Then the names on disk.
        }
        return names;
    }

    internal static LocalizedNames Read(IEnumerable<string> lines, Func<string, string?> resolve)
    {
        var names = new LocalizedNames();
        names.Parse(lines, resolve);
        return names;
    }

    private void Parse(IEnumerable<string> lines, Func<string, string?> resolve)
    {
        string section = "";
        foreach (string line in lines)
        {
            string text = line.Trim();
            if (text.StartsWith('['))
            {
                section = text;
                continue;
            }
            int equals = text.IndexOf('=');
            if (equals <= 0 || text[0] == ';')
                continue;
            string key = text[..equals].TrimEnd(), value = text[(equals + 1)..].TrimStart();
            bool folder = section.Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase) &&
                key.Equals("LocalizedResourceName", StringComparison.OrdinalIgnoreCase);
            if (!folder && !section.Equals("[LocalizedFileNames]", StringComparison.OrdinalIgnoreCase))
                continue;
            // A text that can't be found (its program is gone, say) leaves the name on disk.
            string? name = value.StartsWith('@') ? resolve(value) : value;
            if (string.IsNullOrWhiteSpace(name))
                continue;
            if (folder)
                Folder = name;
            else
                _files[key] = name;
        }
    }

    private static unsafe string? Resolve(string reference)
    {
        char* buffer = stackalloc char[512];
        return SHLoadIndirectString(reference, buffer, 512, 0) >= 0 ? new string(buffer) : null;
    }

    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int SHLoadIndirectString(string source, char* buffer, uint length, nint reserved);
}
