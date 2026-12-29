using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Doorstep.Storage;

namespace Doorstep.Apps;

/// <summary>
/// A pinned folder's icon: up to four of its apps' icons in a 2×2 grid on a rounded plate, like
/// Windows 11's Start folders. Made once per set of apps and kept on disk.
/// </summary>
internal static class FolderIcon
{
    private const int Size = 128; // For Launchpad's big icons; the lists show it at 32.
    private const int IconSize = 48;
    private const int Gap = 8;
    private const int Radius = 24;

    public static string PathFor(IEnumerable<AppEntry> apps)
    {
        string key = string.Join("|", apps.Take(4).Select(a => a.Record.IconPath ?? a.ParsingName));
        return Path.Combine(Dir, $"{Hash(key)}-{Size}.png");
    }

    private static string Dir => Path.Combine(AppPaths.DataDir, "FolderIcons");

    /// <summary>Deletes those of an earlier version, which were smaller. Call off the UI thread.</summary>
    public static void DeleteOld()
    {
        if (!Directory.Exists(Dir))
            return;
        foreach (string path in Directory.EnumerateFiles(Dir, "*.png"))
            if (!path.EndsWith($"-{Size}.png", StringComparison.Ordinal))
                File.Delete(path);
    }

    /// <summary>Writes the icon if it isn't there yet. False if no app icon could be read.</summary>
    public static async Task<bool> EnsureAsync(IReadOnlyList<AppEntry> apps, string path)
    {
        if (File.Exists(path))
            return true;
        var pixels = new byte[Size * Size * 4];
        FillPlate(pixels);

        int start = (Size - (IconSize * 2 + Gap)) / 2;
        int drawn = 0;
        foreach (var (app, slot) in apps.Take(4).Select((a, i) => (a, i)))
        {
            if (app.Record.IconPath is not { } iconPath || !File.Exists(iconPath))
                continue;
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(iconPath);
                using IRandomAccessStream stream = await file.OpenReadAsync();
                var decoder = await BitmapDecoder.CreateAsync(stream);
                var data = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    new BitmapTransform { ScaledWidth = IconSize, ScaledHeight = IconSize, InterpolationMode = BitmapInterpolationMode.Fant },
                    ExifOrientationMode.IgnoreExifOrientation,
                    ColorManagementMode.DoNotColorManage);
                Blend(pixels, data.DetachPixelData(), start + slot % 2 * (IconSize + Gap), start + slot / 2 * (IconSize + Gap));
                drawn++;
            }
            catch (Exception ex)
            {
                ErrorLog.Write("Folder icon", ex);
            }
        }
        if (drawn == 0)
            return false;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        using (var output = File.Create(temp))
        {
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output.AsRandomAccessStream());
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, Size, Size, 96, 96, pixels);
            await encoder.FlushAsync();
        }
        File.Move(temp, path, overwrite: true);
        return true;
    }

    /// <summary>A soft grey rounded square that reads on light and dark menus.</summary>
    private static void FillPlate(byte[] pixels)
    {
        const byte alpha = 0x48, grey = 0x9A;
        byte value = (byte)(grey * alpha / 255);
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                // Distance outside the rounded corner, for a smooth edge.
                double dx = Math.Max(0, Math.Max(Radius - x - 0.5, x + 0.5 - (Size - Radius)));
                double dy = Math.Max(0, Math.Max(Radius - y - 0.5, y + 0.5 - (Size - Radius)));
                double coverage = Math.Clamp(Radius - Math.Sqrt(dx * dx + dy * dy) + 0.5, 0, 1);
                int i = (y * Size + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)(value * coverage);
                pixels[i + 3] = (byte)(alpha * coverage);
            }
        }
    }

    /// <summary>Premultiplied "over" of an icon onto the plate.</summary>
    private static void Blend(byte[] target, byte[] icon, int left, int top)
    {
        for (int y = 0; y < IconSize; y++)
        {
            for (int x = 0; x < IconSize; x++)
            {
                int s = (y * IconSize + x) * 4;
                int d = ((top + y) * Size + left + x) * 4;
                int inverse = 255 - icon[s + 3];
                for (int c = 0; c < 4; c++)
                    target[d + c] = (byte)Math.Min(255, icon[s + c] + target[d + c] * inverse / 255);
            }
        }
    }

    private static string Hash(string text)
    {
        var bytes = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes, 0, 8);
    }
}
