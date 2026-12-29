namespace Doorstep.Storage;

internal static class AppPaths
{
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Doorstep");

    public static string IconCacheDir { get; } = Path.Combine(DataDir, "icons");
    public static string AppSnapshot { get; } = Path.Combine(DataDir, "apps.json");
    public static string State { get; } = Path.Combine(DataDir, "state.json");

    public static void Ensure()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(IconCacheDir);
    }

    /// <summary>
    /// Write via temp file + rename so a crash never leaves a truncated file. Flushed first: after
    /// a power cut the rename can have reached the disk without the contents.
    /// </summary>
    public static void WriteAtomic(string path, byte[] bytes)
    {
        string temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(bytes);
            file.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Keeps a copy of a file that couldn't be read, before something is saved over it.</summary>
    public static void KeepBadCopy(string path)
    {
        if (File.Exists(path))
            File.Copy(path, path + ".bad", overwrite: true);
    }

    /// <summary>
    /// Some editors (and PowerShell 5's Set-Content) save UTF-8 with a BOM, which the span overload
    /// of the JSON deserializer rejects.
    /// </summary>
    public static ReadOnlySpan<byte> WithoutBom(ReadOnlySpan<byte> json) =>
        json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? json[3..] : json;

    /// <summary>
    /// On a server or a mapped drive. Checking whether such a path exists can hang for many
    /// seconds while the server is away, so the UI thread doesn't ask.
    /// </summary>
    public static bool IsNetwork(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            return true;
        // The drive's type is known without contacting it.
        return path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0]) &&
               new DriveInfo(path[..1]).DriveType == DriveType.Network;
    }

    /// <summary>
    /// A cached icon's date says when it was last needed, so <see cref="DeleteOldFileIcons"/>
    /// leaves the ones in use alone.
    /// </summary>
    public static void MarkIconUsed(string path)
    {
        try
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromDays(1))
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Being read right now. There's always a next time.
        }
    }

    /// <summary>
    /// Deletes icons of files that haven't been shown for a month; they're made again when needed.
    /// Not the apps' icons. Call off the UI thread.
    /// </summary>
    public static void DeleteOldFileIcons()
    {
        var limit = DateTime.UtcNow.AddDays(-30);
        foreach (string path in Directory.EnumerateFiles(IconCacheDir, "f*.png"))
            if (IsFileIcon(Path.GetFileName(path)) && File.GetLastWriteTimeUtc(path) < limit)
                File.Delete(path);
    }

    // "f", a hash of 16 digits, "-64.png". An app's icon is the hash first, and that can start with f too.
    internal static bool IsFileIcon(string name) =>
        name.Length > 17 && name[0] == 'f' && name[17] == '-' && name.AsSpan(1, 16).IndexOfAnyExcept("0123456789abcdef") < 0;
}
