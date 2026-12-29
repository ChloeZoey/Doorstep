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

    /// <summary>Write via temp file + rename so a crash never leaves a truncated file.</summary>
    public static void WriteAtomic(string path, byte[] bytes)
    {
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }
}
