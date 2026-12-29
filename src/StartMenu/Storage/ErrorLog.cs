namespace Doorstep.Storage;

/// <summary>
/// Appends unexpected exceptions to %LOCALAPPDATA%\Doorstep\error.log, so problems in the
/// Release build (no debugger output) can be diagnosed. Kept under 256 KB.
/// </summary>
internal static class ErrorLog
{
    private static readonly Lock Gate = new();
    public static string FilePath => Path.Combine(AppPaths.DataDir, "error.log");

    public static void Write(string context, Exception ex)
    {
        System.Diagnostics.Debug.WriteLine($"{context}: {ex}");
        try
        {
            lock (Gate)
            {
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 256 * 1024)
                    info.Delete();
                File.AppendAllText(FilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}: {ex}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never throw.
        }
    }
}
