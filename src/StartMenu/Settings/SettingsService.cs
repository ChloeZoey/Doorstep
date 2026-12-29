using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Dispatching;
using Doorstep.Storage;

namespace Doorstep.Settings;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(StartSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>
/// Owns settings.json. Changes made in-app are applied immediately and saved with a short debounce;
/// edits made to the file by hand are picked up live. All members are used on the UI thread.
/// </summary>
internal sealed class SettingsService : IDisposable
{
    public static string FilePath { get; } = Path.Combine(AppPaths.DataDir, "settings.json");

    private readonly DispatcherQueueTimer _saveTimer;
    private readonly DispatcherQueueTimer _reloadTimer;
    private FileSystemWatcher? _watcher;
    private byte[] _lastWritten = [];
    private int _reloadAttempts;

    public SettingsService(DispatcherQueue ui)
    {
        _saveTimer = ui.CreateTimer();
        _saveTimer.Interval = TimeSpan.FromMilliseconds(250);
        _saveTimer.IsRepeating = false;
        _saveTimer.Tick += (_, _) => Save();

        _reloadTimer = ui.CreateTimer();
        _reloadTimer.Interval = TimeSpan.FromMilliseconds(300);
        _reloadTimer.IsRepeating = false;
        _reloadTimer.Tick += (_, _) => Reload();

        // FileSystemWatcher raises on a pool thread; hop to the UI thread before touching state.
        _scheduleReload = () => ui.TryEnqueue(() =>
        {
            _reloadTimer.Stop();
            _reloadTimer.Start();
        });
    }

    private readonly Action _scheduleReload;

    public StartSettings Current { get; private set; } = new();

    /// <summary>Set when settings.json can't be parsed; the previous settings stay in effect.</summary>
    public string? LoadError { get; private set; }

    /// <summary>Raised after any change. The argument is whoever made it (null = the file).</summary>
    public event Action<object?>? Changed;

    public void Load()
    {
        if (File.Exists(FilePath))
            Reload();
        else
            Save();

        _watcher = new FileSystemWatcher(AppPaths.DataDir, Path.GetFileName(FilePath))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
        };
        _watcher.Changed += (_, _) => _scheduleReload();
        _watcher.Created += (_, _) => _scheduleReload();
        _watcher.Renamed += (_, _) => _scheduleReload();
        _watcher.EnableRaisingEvents = true;
    }

    public void Update(Action<StartSettings> change, object? source = null)
    {
        change(Current);
        Current.Normalize();
        _saveTimer.Stop();
        _saveTimer.Start();
        Changed?.Invoke(source);
    }

    public void ResetToDefaults(object? source = null)
    {
        Current = new StartSettings();
        Save();
        Changed?.Invoke(source);
    }

    public void Save()
    {
        _saveTimer.Stop();
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(Current, SettingsJsonContext.Default.StartSettings);
            _lastWritten = bytes;
            AppPaths.WriteAtomic(FilePath, bytes);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Settings save failed: {ex}");
        }
    }

    private void Reload()
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(FilePath);
            _reloadAttempts = 0;
        }
        catch (IOException) when (++_reloadAttempts < 5)
        {
            // Editors often hold the file briefly while saving.
            _reloadTimer.Start();
            return;
        }
        catch (Exception ex)
        {
            SetError($"Couldn't read settings.json: {ex.Message}");
            return;
        }

        if (bytes.AsSpan().SequenceEqual(_lastWritten))
            return; // Our own write.

        try
        {
            // Some editors (and PowerShell 5's Set-Content) save UTF-8 with a BOM, which the span
            // overload of the deserializer rejects.
            ReadOnlySpan<byte> json = bytes;
            if (json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
                json = json[3..];
            var loaded = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.StartSettings) ?? new StartSettings();
            loaded.Normalize();
            Current = loaded;
            _lastWritten = bytes;
            LoadError = null;
            Changed?.Invoke(null);
        }
        catch (JsonException ex)
        {
            SetError($"settings.json has an error{(ex.LineNumber is { } line ? $" on line {line + 1}" : "")}: {ex.Message}");
        }
    }

    private void SetError(string message)
    {
        LoadError = message;
        Changed?.Invoke(null);
    }

    public void Dispose()
    {
        if (_saveTimer.IsRunning)
            Save();
        _watcher?.Dispose();
    }
}
