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
    AllowTrailingCommas = true,
    Converters =
    [
        typeof(LenientEnum<BackdropKind>), typeof(LenientEnum<ThemeMode>), typeof(LenientEnum<CornerStyle>),
        typeof(LenientEnum<IconSize>), typeof(LenientEnum<StartPage>), typeof(LenientEnum<MenuStyle>),
        typeof(LenientEnum<MenuPlacement>), typeof(LenientEnum<MonitorChoice>), typeof(LenientEnum<FooterFolder>),
        typeof(LenientEnum<LaunchpadDensity>), typeof(LenientEnum<WebSearchEngine>),
    ])]
[JsonSerializable(typeof(StartSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>
/// Reads a name it doesn't know (a typo, or a choice from a newer version) as a value that isn't
/// defined, which <see cref="StartSettings.Normalize"/> turns into the default. The standard
/// converter rejects the whole file instead.
/// </summary>
internal sealed class LenientEnum<T> : JsonConverter<T> where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? name = reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number when reader.TryGetInt32(out int number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => null,
        };
        reader.Skip(); // Past the rest, if it's a list or an object.
        return Parse(name);
    }

    public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        Parse(reader.GetString());

    private static T Parse(string? name) =>
        Enum.TryParse(name, ignoreCase: true, out T value) ? value : Enum.Parse<T>("-1");

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());

    public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WritePropertyName(value.ToString());
}

/// <summary>
/// Owns settings.json. Changes made in-app are applied immediately and saved with a short debounce;
/// edits made to the file by hand are picked up live. The menu and the settings window each have one
/// of these, in their own processes, so a save starts from what the file holds by then. All members
/// are used on the UI thread.
/// </summary>
internal sealed class SettingsService : IDisposable
{
    public static string FilePath { get; } = Path.Combine(AppPaths.DataDir, "settings.json");

    private readonly DispatcherQueueTimer _saveTimer;
    private readonly DispatcherQueueTimer _reloadTimer;
    private FileSystemWatcher? _watcher;

    /// <summary>What the file held when it was last read or written here. Null before that.</summary>
    private byte[]? _lastWritten;

    /// <summary>Changes that aren't in the file yet.</summary>
    private readonly List<Action<StartSettings>> _pending = [];

    /// <summary>Reset to defaults, and not in the file yet: the save doesn't keep anything from the file.</summary>
    private bool _startOver;
    private int _reloadAttempts;
    private int _saveAttempts;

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

    /// <summary>Set when settings.json can't be used; the previous settings stay in effect.</summary>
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

    /// <summary>
    /// Makes a change. It can run again, on settings read anew from the file, so it should only
    /// depend on its argument and on values captured beforehand (not on what a control shows).
    /// </summary>
    public void Update(Action<StartSettings> change, object? source = null)
    {
        change(Current);
        Current.Normalize();
        _pending.Add(change);
        _saveTimer.Stop();
        _saveTimer.Start();
        Changed?.Invoke(source);
    }

    public void ResetToDefaults(object? source = null)
    {
        Current = new StartSettings();
        _pending.Clear();
        _startOver = true;
        Save();
        Changed?.Invoke(source);
    }

    public void Save()
    {
        _saveTimer.Stop();
        bool othersChanges = false;
        try
        {
            // Open while the file is read and written, so the menu and the settings window don't
            // save over each other. While the other one has it this throws, and is tried again.
            using var turn = new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            if (File.Exists(FilePath) && File.ReadAllBytes(FilePath) is var bytes && !IsLastWritten(bytes))
            {
                try
                {
                    var saved = Parse(bytes);
                    if (!_startOver)
                    {
                        Replay(saved);
                        Current = saved;
                        othersChanges = true;
                    }
                }
                catch (JsonException)
                {
                    AppPaths.KeepBadCopy(FilePath); // It's replaced below.
                }
            }

            bytes = JsonSerializer.SerializeToUtf8Bytes(Current, SettingsJsonContext.Default.StartSettings);
            AppPaths.WriteAtomic(FilePath, bytes);
            _lastWritten = bytes;
        }
        catch (Exception ex)
        {
            // Usually another program has the file open. The changes stay pending, for the next try.
            if (++_saveAttempts < 5)
            {
                _saveTimer.Start();
                return;
            }
            _saveAttempts = 0;
            ErrorLog.Write("Settings save", ex);
            return;
        }
        _saveAttempts = 0;
        _pending.Clear();
        _startOver = false;
        if (othersChanges || LoadError is not null)
        {
            LoadError = null;
            Changed?.Invoke(null);
        }
    }

    private bool IsLastWritten(byte[] bytes) => _lastWritten is not null && bytes.AsSpan().SequenceEqual(_lastWritten);

    /// <summary>Repeats the changes that aren't in the file yet.</summary>
    private void Replay(StartSettings settings)
    {
        foreach (var change in _pending)
            change(settings);
        settings.Normalize();
    }

    internal static StartSettings Parse(ReadOnlySpan<byte> json)
    {
        var settings = JsonSerializer.Deserialize(AppPaths.WithoutBom(json), SettingsJsonContext.Default.StartSettings) ?? new StartSettings();
        settings.Normalize();
        return settings;
    }

    private void Reload()
    {
        if (_startOver)
            return; // The file is about to be replaced.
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
            _reloadAttempts = 0;
            SetError("settings.json can't be opened. Another program may be using it, or it was deleted.", ex);
            return;
        }

        if (IsLastWritten(bytes))
        {
            // Our own write, or a mistake that was undone.
            if (LoadError is not null)
            {
                LoadError = null;
                Changed?.Invoke(null);
            }
            return;
        }

        try
        {
            var loaded = Parse(bytes);
            Replay(loaded);
            Current = loaded;
            _lastWritten = bytes;
            LoadError = null;
            Changed?.Invoke(null);
        }
        catch (JsonException ex)
        {
            SetError(Describe(ex, bytes.Length), ex);
        }
    }

    /// <summary>
    /// Where the mistake is. The exception's own message isn't for people, and in the Release build
    /// it's only the name of a text that was left out.
    /// </summary>
    internal static string Describe(JsonException ex, int length)
    {
        if (length == 0)
            return "settings.json is empty.";
        string near = ex.Path is { Length: > 2 } path ? $", at “{path[2..]}”" : ""; // Starts with "$."
        return ex.LineNumber is { } line ? $"There's a mistake on line {line + 1}{near}." : $"There's a mistake in it{near}.";
    }

    private void SetError(string message, Exception ex)
    {
        ErrorLog.Write($"Settings: {message}", ex);
        string inUse = _lastWritten is null ? "The default settings are in use" : "The last valid settings are still in use";
        LoadError = $"{message} {inUse}. If you change a setting here, the file is replaced and the old one is kept as settings.json.bad.";
        Changed?.Invoke(null);
    }

    public void Dispose()
    {
        // The timer won't run any more, so a file that's in use for a moment is waited for here.
        for (int i = 0; i < 5 && (_pending.Count > 0 || _startOver); i++)
        {
            if (i > 0)
                Thread.Sleep(100);
            Save();
        }
        _saveTimer.Stop();
        _watcher?.Dispose();
    }
}
