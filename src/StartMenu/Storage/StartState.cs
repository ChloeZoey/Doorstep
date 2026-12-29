using System.Text.Json;
using System.Text.Json.Serialization;
using Doorstep.Apps;

namespace Doorstep.Storage;

public sealed class UsageInfo
{
    public int Count { get; set; }
    public DateTime LastUtc { get; set; }
}

public sealed class StartState
{
    /// <summary>Pinned apps by parsing name, in display order. Null until first run initializes it.</summary>
    public List<string>? Pins { get; set; }

    /// <summary>Launch counts by parsing name, used to rank search results.</summary>
    public Dictionary<string, UsageInfo> Usage { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// When each app (by parsing name) first appeared, to find newly installed ones. Apps present
    /// the first time Doorstep ran are recorded as <see cref="DateTime.MinValue"/>.
    /// </summary>
    public Dictionary<string, DateTime> FirstSeen { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Items removed from Recommended: file paths and app parsing names.</summary>
    public List<string> HiddenRecommended { get; set; } = [];

    /// <summary>Windows 10 style tile sizes by parsing name ("Small", "Wide", "Large"; Medium when absent).</summary>
    public Dictionary<string, string> TileSizes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Folders of pinned apps, by id. A folder's place among the pins is its id in <see cref="Pins"/>.</summary>
    public Dictionary<string, PinFolder> Folders { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Windows 10 style: named groups of tiles, each tile (a pin: app or folder id) at a cell of
    /// its group's grid. Kept in step with <see cref="Pins"/> by the layout (TileBoard.Sync).
    /// </summary>
    public List<TileGroup> TileGroups { get; set; } = [];

    /// <summary>
    /// Fills in what's missing and drops empty entries, so a damaged or hand-edited file can't trip
    /// up the menu later. Also gives the dictionaries their comparers back.
    /// </summary>
    public void Normalize()
    {
        Pins?.RemoveAll(string.IsNullOrWhiteSpace);
        Usage = Copy(Usage, StringComparer.OrdinalIgnoreCase, u => u is not null);
        FirstSeen = Copy(FirstSeen, StringComparer.OrdinalIgnoreCase, _ => true);
        TileSizes = Copy(TileSizes, StringComparer.OrdinalIgnoreCase, s => s is not null);
        Folders = Copy(Folders, StringComparer.Ordinal, f => f is not null);
        foreach (var folder in Folders.Values)
        {
            folder.Name ??= "Folder";
            folder.Apps ??= [];
            folder.Apps.RemoveAll(string.IsNullOrWhiteSpace);
        }
        HiddenRecommended ??= [];
        HiddenRecommended.RemoveAll(string.IsNullOrWhiteSpace);
        TileGroups ??= [];
        TileGroups.RemoveAll(g => g is null);
        foreach (var group in TileGroups)
        {
            group.Name ??= "";
            group.Tiles ??= [];
            group.Tiles.RemoveAll(t => t is null || string.IsNullOrWhiteSpace(t.Id));
            foreach (var tile in group.Tiles)
            {
                // Far beyond any real board; the layout goes through the rows one by one.
                tile.Col = Math.Clamp(tile.Col, -1, 100);
                tile.Row = Math.Clamp(tile.Row, 0, 10000);
            }
        }
    }

    private static Dictionary<string, T> Copy<T>(Dictionary<string, T>? from, StringComparer comparer, Func<T, bool> keep)
    {
        var copy = new Dictionary<string, T>(comparer);
        foreach (var (key, value) in from ?? [])
            if (keep(value))
                copy.TryAdd(key, value); // Two spellings of one name: the first wins.
        return copy;
    }
}

public sealed class TileGroup
{
    public string Name { get; set; } = "";
    public List<TilePlace> Tiles { get; set; } = [];
}

/// <summary>A tile's place in its group, in small-tile cells. Col below 0: not placed yet.</summary>
public sealed class TilePlace
{
    public string Id { get; set; } = "";
    public int Col { get; set; }
    public int Row { get; set; }
}

public sealed class PinFolder
{
    public string Name { get; set; } = "Folder";

    /// <summary>Its apps by parsing name, in order.</summary>
    public List<string> Apps { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(StartState))]
[JsonSerializable(typeof(List<AppRecord>))]
internal sealed partial class StartJsonContext : JsonSerializerContext;

/// <summary>
/// Pins and usage. Only touched on the UI thread; saves are debounced, serialized on the UI thread
/// (microseconds) and written to disk on the thread pool.
/// </summary>
internal sealed class StateStore
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _saveTimer;
    private readonly Lock _writeLock = new();

    /// <summary>
    /// state.json couldn't be read, so the next save copies it aside first. Without a copy nothing
    /// is saved: the pins in that file would be gone.
    /// </summary>
    private bool _keepBadCopy;

    public StateStore(Microsoft.UI.Dispatching.DispatcherQueue dispatcher)
    {
        _saveTimer = dispatcher.CreateTimer();
        _saveTimer.Interval = TimeSpan.FromMilliseconds(500);
        _saveTimer.IsRepeating = false;
        _saveTimer.Tick += (_, _) => Save();
    }

    public StartState State { get; private set; } = new();

    public event Action? PinsChanged;

    public void Load()
    {
        try
        {
            if (File.Exists(AppPaths.State))
                State = Read(ReadFile(AppPaths.State));
        }
        catch (Exception ex)
        {
            ErrorLog.Write("state.json couldn't be read; the next save keeps it as state.json.bad", ex);
            _keepBadCopy = true;
        }
    }

    internal static StartState Read(ReadOnlySpan<byte> json)
    {
        var state = JsonSerializer.Deserialize(AppPaths.WithoutBom(json), StartJsonContext.Default.StartState) ?? new StartState();
        state.Normalize();
        return state;
    }

    /// <summary>Backup and antivirus programs can hold a file for a moment; wait for them a little.</summary>
    private static byte[] ReadFile(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return File.ReadAllBytes(path);
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(50);
            }
        }
    }

    public const string FolderPrefix = "folder:";

    public static bool IsFolderId(string pin) => pin.StartsWith(FolderPrefix, StringComparison.Ordinal);

    /// <summary>Pinned on its own or in a folder.</summary>
    public bool IsPinned(AppEntry app) =>
        State.Pins?.Contains(app.ParsingName, StringComparer.OrdinalIgnoreCase) == true || FolderOf(app) is not null;

    /// <summary>The id of the folder holding the app, if any.</summary>
    public string? FolderOf(AppEntry app) => State.Folders
        .FirstOrDefault(f => f.Value.Apps.Contains(app.ParsingName, StringComparer.OrdinalIgnoreCase)).Key;

    public PinFolder? Folder(string id) => State.Folders.GetValueOrDefault(id);

    /// <summary>
    /// Puts <paramref name="app"/> in a folder with the pin <paramref name="targetPin"/>: into it
    /// if it's a folder, else a new folder in its place.
    /// </summary>
    public void GroupWith(string targetPin, AppEntry app)
    {
        if (State.Pins is not { } pins || string.Equals(targetPin, app.ParsingName, StringComparison.OrdinalIgnoreCase))
            return;
        RemoveEverywhere(app.ParsingName);
        if (IsFolderId(targetPin))
        {
            if (Folder(targetPin) is not { } folder)
                return;
            folder.Apps.Add(app.ParsingName);
        }
        else
        {
            int index = pins.FindIndex(p => string.Equals(p, targetPin, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                // Not pinned yet (Launchpad shows every app): the new folder goes at the end of the pins.
                pins.Add(targetPin);
                index = pins.Count - 1;
            }
            string id = FolderPrefix + Guid.NewGuid().ToString("N")[..8];
            pins[index] = id;
            RenamePlace(targetPin, id); // The folder takes the tile's place.
            State.Folders[id] = new PinFolder { Apps = [targetPin, app.ParsingName] };
        }
        TidyFolders();
        OnPinsChanged();
    }

    /// <summary>Takes the app out of its folder, to just after the folder.</summary>
    public void RemoveFromFolder(AppEntry app)
    {
        if (FolderOf(app) is not { } id || State.Pins is not { } pins)
            return;
        State.Folders[id].Apps.RemoveAll(a => string.Equals(a, app.ParsingName, StringComparison.OrdinalIgnoreCase));
        pins.Insert(pins.IndexOf(id) + 1, app.ParsingName);
        PlaceNear(id, app.ParsingName);
        TidyFolders();
        OnPinsChanged();
    }

    public void RenameFolder(string id, string name)
    {
        name = name.Trim();
        if (Folder(id) is not { } folder || name.Length == 0 || folder.Name == name)
            return;
        folder.Name = name;
        OnPinsChanged();
    }

    /// <summary>Puts the folder's apps back among the pins where it was.</summary>
    public void Ungroup(string id)
    {
        if (State.Pins is not { } pins || Folder(id) is not { } folder)
            return;
        int index = pins.IndexOf(id);
        if (index >= 0)
        {
            pins.RemoveAt(index);
            pins.InsertRange(index, folder.Apps);
        }
        foreach (string app in folder.Apps.Skip(1))
            PlaceNear(id, app);
        if (folder.Apps.Count > 0)
            RenamePlace(id, folder.Apps[0]);
        State.Folders.Remove(id);
        OnPinsChanged();
    }

    private void RemoveEverywhere(string parsingName)
    {
        State.Pins?.RemoveAll(p => string.Equals(p, parsingName, StringComparison.OrdinalIgnoreCase));
        foreach (var folder in State.Folders.Values)
            folder.Apps.RemoveAll(a => string.Equals(a, parsingName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A folder down to one app becomes that app again; an empty or unplaced one goes.</summary>
    private void TidyFolders()
    {
        var pins = State.Pins ??= [];
        foreach (var (id, folder) in State.Folders.ToList())
        {
            int index = pins.IndexOf(id);
            if (index < 0 || folder.Apps.Count == 0)
            {
                if (index >= 0)
                    pins.RemoveAt(index);
                State.Folders.Remove(id);
            }
            else if (folder.Apps.Count == 1)
            {
                pins[index] = folder.Apps[0];
                RenamePlace(id, folder.Apps[0]);
                State.Folders.Remove(id);
            }
        }
    }

    public void Pin(AppEntry app)
    {
        State.Pins ??= [];
        if (!IsPinned(app))
        {
            State.Pins.Add(app.ParsingName);
            OnPinsChanged();
        }
    }

    public void Unpin(AppEntry app)
    {
        if (!IsPinned(app))
            return;
        RemoveEverywhere(app.ParsingName);
        TidyFolders();
        OnPinsChanged();
    }

    /// <summary>The pins, their folders and tiles at one moment, for <see cref="RestorePins"/>.</summary>
    public sealed record PinsCopy(List<string>? Pins, Dictionary<string, PinFolder> Folders, List<TileGroup> TileGroups);

    public PinsCopy CopyPins() => new(
        State.Pins?.ToList(),
        State.Folders.ToDictionary(f => f.Key, f => new PinFolder { Name = f.Value.Name, Apps = f.Value.Apps.ToList() }, State.Folders.Comparer),
        State.TileGroups.Select(g => new TileGroup
        {
            Name = g.Name,
            Tiles = g.Tiles.Select(t => new TilePlace { Id = t.Id, Col = t.Col, Row = t.Row }).ToList(),
        }).ToList());

    /// <summary>Puts everything back where it was. The copy is used up: it becomes the state.</summary>
    public void RestorePins(PinsCopy copy)
    {
        (State.Pins, State.Folders, State.TileGroups) = copy;
        OnPinsChanged();
    }

    public void MovePin(AppEntry app, int newIndex)
    {
        if (State.Pins is not { } pins)
            return;
        int index = pins.FindIndex(p => string.Equals(p, app.ParsingName, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            return;
        pins.RemoveAt(index);
        pins.Insert(Math.Clamp(newIndex, 0, pins.Count), app.ParsingName);
        OnPinsChanged();
    }

    /// <summary>
    /// Apply a new order for the pins that are visible. Pins of apps that are hidden or not
    /// installed right now (e.g. on a removable drive) stay where they are among them.
    /// </summary>
    public void ReorderPins(IEnumerable<string> visibleOrder)
    {
        var order = visibleOrder.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var visible = order.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var next = new Queue<string>(order);
        // Each place a visible pin had takes the next one of the new order.
        var updated = (State.Pins ?? []).Select(pin => visible.Contains(pin) && next.Count > 0 ? next.Dequeue() : pin).ToList();
        updated.AddRange(next); // Ones that weren't pinned before.
        if (State.Pins is not null && updated.SequenceEqual(State.Pins, StringComparer.OrdinalIgnoreCase))
            return;
        State.Pins = updated;
        OnPinsChanged();
    }

    public void SetDefaultPins(IEnumerable<string> parsingNames)
    {
        State.Pins = parsingNames.ToList();
        OnPinsChanged();
    }

    public void RecordLaunch(AppEntry app)
    {
        if (!State.Usage.TryGetValue(app.ParsingName, out var usage))
            State.Usage[app.ParsingName] = usage = new UsageInfo();
        usage.Count++;
        usage.LastUtc = DateTime.UtcNow;
        ScheduleSave();
    }

    public int LaunchCount(AppEntry app) => State.Usage.TryGetValue(app.ParsingName, out var u) ? u.Count : 0;

    /// <summary>
    /// Records apps seen for the first time. On the very first scan everything is marked as
    /// pre-existing, so a fresh install doesn't call every app "Recently added".
    /// </summary>
    public void TrackFirstSeen(IReadOnlyList<AppEntry> apps)
    {
        if (apps.Count == 0)
            return;
        bool firstRun = State.FirstSeen.Count == 0;
        var stamp = firstRun ? DateTime.MinValue : DateTime.UtcNow;
        bool changed = false;
        foreach (var app in apps)
        {
            if (State.FirstSeen.TryAdd(app.ParsingName, stamp))
                changed = true;
        }
        if (changed)
            ScheduleSave();
    }

    public DateTime? FirstSeen(AppEntry app) =>
        State.FirstSeen.TryGetValue(app.ParsingName, out var time) && time != DateTime.MinValue ? time : null;

    public string TileSize(AppEntry app) => TileSize(app.ParsingName);

    public string TileSize(string pin) => State.TileSizes.TryGetValue(pin, out var size) ? size : "Medium";

    /// <summary>The tile groups changed (moved, named): redraw and save.</summary>
    public void TilesChanged() => OnPinsChanged();

    /// <summary>Saves soon without telling anyone (for tidying the layout does as it draws).</summary>
    public void SaveSoon() => ScheduleSave();

    private void RenamePlace(string oldId, string newId)
    {
        foreach (var group in State.TileGroups)
            foreach (var place in group.Tiles)
                if (string.Equals(place.Id, oldId, StringComparison.OrdinalIgnoreCase))
                    place.Id = newId;
    }

    /// <summary>Puts a tile in the same group as another, at the first free spot there.</summary>
    private void PlaceNear(string nearId, string id)
    {
        var group = State.TileGroups.FirstOrDefault(g => g.Tiles.Any(t => string.Equals(t.Id, nearId, StringComparison.OrdinalIgnoreCase)));
        if (group is null)
            return;
        foreach (var g in State.TileGroups)
            g.Tiles.RemoveAll(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
        group.Tiles.Add(new TilePlace { Id = id, Col = -1 });
    }

    public void SetTileSize(AppEntry app, string size)
    {
        if (size == "Medium")
            State.TileSizes.Remove(app.ParsingName);
        else
            State.TileSizes[app.ParsingName] = size;
        OnPinsChanged();
    }

    public bool IsHiddenFromRecommended(string key) =>
        State.HiddenRecommended.Contains(key, StringComparer.OrdinalIgnoreCase);

    public void HideFromRecommended(string key)
    {
        if (IsHiddenFromRecommended(key))
            return;
        State.HiddenRecommended.Add(key);
        // Keep the list from growing forever; old entries have long left the recent list anyway.
        if (State.HiddenRecommended.Count > 200)
            State.HiddenRecommended.RemoveRange(0, State.HiddenRecommended.Count - 200);
        ScheduleSave();
    }

    public void ShowInRecommended(string key)
    {
        if (State.HiddenRecommended.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) > 0)
            ScheduleSave();
    }

    private void OnPinsChanged()
    {
        PinsChanged?.Invoke();
        ScheduleSave();
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Call on the UI thread.</summary>
    public void Save(bool synchronous = false)
    {
        _saveTimer.Stop();
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(State, StartJsonContext.Default.StartState);
        void Write()
        {
            try
            {
                lock (_writeLock) // Two queued writes must not share the temp file.
                {
                    if (_keepBadCopy)
                    {
                        AppPaths.KeepBadCopy(AppPaths.State);
                        _keepBadCopy = false;
                    }
                    AppPaths.WriteAtomic(AppPaths.State, bytes);
                }
            }
            catch (Exception ex)
            {
                ErrorLog.Write("State save", ex);
            }
        }
        if (synchronous)
            Write();
        else
            _ = Task.Run(Write);
    }
}
