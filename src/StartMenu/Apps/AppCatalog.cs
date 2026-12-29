using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel;
using Doorstep.Native;
using Doorstep.Storage;

namespace Doorstep.Apps;

/// <summary>
/// All installed apps. Startup shows the last snapshot from disk immediately; a background scan of
/// shell:AppsFolder then refreshes it. Start Menu folder changes and package installs trigger
/// debounced rescans. <see cref="Changed"/> is raised on the UI thread.
/// </summary>
internal sealed class AppCatalog : IDisposable
{
    public const int IconSize = 64; // Physical px; covers 32 logical px at 200%.

    // For big icons, made besides the others once a style needs them. (0: none does.)
    private static readonly int[] LargeIconSizes = [128, 256];
    private int _largeIconSize;
    private bool _started;

    /// <summary>
    /// The style shows icons of this many physical pixels: makes sure there are icon files big
    /// enough. The lists change (<see cref="Changed"/>) once they're there.
    /// </summary>
    public void NeedIcons(double pixels)
    {
        if (pixels <= Math.Max(IconSize, _largeIconSize))
            return;
        _largeIconSize = LargeIconSizes.FirstOrDefault(s => s >= pixels, LargeIconSizes[^1]);
        if (_started)
            _ = ScanAsync(); // Else the first scan makes them.
    }

    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _rescanTimer;
    private readonly List<FileSystemWatcher> _watchers = [];
    private PackageCatalog? _packages;
    private int _scanning;      // 1 while a scan runs.
    private bool _rescanQueued; // UI thread only.

    public AppCatalog(DispatcherQueue ui)
    {
        _ui = ui;
        _rescanTimer = ui.CreateTimer();
        _rescanTimer.Interval = TimeSpan.FromSeconds(2);
        _rescanTimer.IsRepeating = false;
        _rescanTimer.Tick += (_, _) => _ = ScanAsync();
    }

    /// <summary>
    /// Sorted by name, without the apps hidden in settings: what every part of the menu shows.
    /// Replaced wholesale on change; never mutated.
    /// </summary>
    public IReadOnlyList<AppEntry> Apps { get; private set; } = [];

    /// <summary>Every installed app, hidden ones included.</summary>
    public IReadOnlyList<AppEntry> AllApps { get; private set; } = [];

    private HashSet<string> _hidden = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Sets which apps are hidden; raises Changed if that changes what's shown.</summary>
    public void SetHidden(IEnumerable<string> parsingNames)
    {
        var hidden = new HashSet<string>(parsingNames, StringComparer.OrdinalIgnoreCase);
        if (hidden.SetEquals(_hidden))
            return;
        _hidden = hidden;
        Apps = AllApps.Where(a => !_hidden.Contains(a.ParsingName)).ToList();
        Listing = BuildListing();
        Changed?.Invoke();
    }

    private (Dictionary<string, string> Shortcuts, Dictionary<string, string> FolderNames) _folders =
        (new(StringComparer.CurrentCultureIgnoreCase), new(StringComparer.OrdinalIgnoreCase));
    private bool _tidy = true, _onePerFolder = true, _foldersFirst;

    private AppListing BuildListing() =>
        AppListing.Build(Apps, _folders.Shortcuts, _tidy, _onePerFolder, _foldersFirst, _folders.FolderNames);

    /// <summary>How the lists show <see cref="Apps"/>: see AppListing. Replaced on change.</summary>
    public AppListing Listing { get; private set; } = AppListing.Empty;

    /// <summary>Sets how the lists are tidied; raises Changed if that changes anything.</summary>
    public void SetListing(bool tidy, bool onePerFolder, bool foldersFirst)
    {
        if (tidy == _tidy && onePerFolder == _onePerFolder && foldersFirst == _foldersFirst)
            return;
        (_tidy, _onePerFolder, _foldersFirst) = (tidy, onePerFolder, foldersFirst);
        Listing = BuildListing();
        Changed?.Invoke();
    }

    public TimeSpan LastScanDuration { get; private set; }

    public event Action? Changed;

    public AppEntry? Find(string parsingName) =>
        Apps.FirstOrDefault(a => string.Equals(a.ParsingName, parsingName, StringComparison.OrdinalIgnoreCase));

    public void Start()
    {
        LoadSnapshot();
        _started = true;
        _ = ScanAsync();
        StartWatching();
    }

    private void LoadSnapshot()
    {
        try
        {
            if (!File.Exists(AppPaths.AppSnapshot))
                return;
            var records = JsonSerializer.Deserialize(AppPaths.WithoutBom(File.ReadAllBytes(AppPaths.AppSnapshot)), StartJsonContext.Default.ListAppRecord);
            if (records is { Count: > 0 })
                Publish(records, null);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("App list snapshot", ex); // The scan makes a new one.
        }
    }

    public async Task ScanAsync()
    {
        if (Interlocked.Exchange(ref _scanning, 1) == 1)
        {
            _rescanQueued = true;
            return;
        }
        try
        {
            var stopwatch = Stopwatch.StartNew();
            int large = _largeIconSize;
            var records = await Task.Run(() =>
            {
                var list = AppsNative.Enumerate(AppPaths.IconCacheDir, IconSize, refreshIcons: false);
                if (large > 0)
                {
                    var paths = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                    foreach (var app in AppsNative.Enumerate(AppPaths.IconCacheDir, large, refreshIcons: false))
                        paths[app.ParsingName] = app.IconPath;
                    list = list.ConvertAll(r => r with { LargeIconPath = paths.GetValueOrDefault(r.ParsingName) });
                }
                SaveSnapshot(list);
                return (List: list, Folders: Layouts.ProgramsTree.ReadShortcutFolders());
            });
            LastScanDuration = stopwatch.Elapsed;
            Publish(records.List, records.Folders);
            CheckForLateShortcuts(records.List, records.Folders.Shortcuts);
            _rescanQueued |= large != _largeIconSize; // Asked for meanwhile.
            _ = Task.Run(CleanIcons);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("App scan", ex);
        }
        finally
        {
            Volatile.Write(ref _scanning, 0);
            if (_rescanQueued)
            {
                _rescanQueued = false;
                ScheduleRescan();
            }
        }
    }

    /// <summary>For the next start. If it can't be written, the scan still counts.</summary>
    private static void SaveSnapshot(List<AppRecord> list)
    {
        try
        {
            AppPaths.WriteAtomic(AppPaths.AppSnapshot, JsonSerializer.SerializeToUtf8Bytes(list, StartJsonContext.Default.ListAppRecord));
        }
        catch (Exception ex)
        {
            ErrorLog.Write("App list snapshot", ex);
        }
    }

    private static void CleanIcons()
    {
        try
        {
            AppPaths.DeleteOldFileIcons();
            FolderIcon.DeleteOld();
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Icon cleanup", ex);
        }
    }

    // Retries used for shortcuts Windows hasn't listed yet (see CheckForLateShortcuts). Only after
    // a change: some shortcuts (to a .txt, say) never get listed, and startup needn't chase them.
    private static readonly int[] LateRetryDelays = [3, 8, 20, 45];
    private int _lateRetries = LateRetryDelays.Length;
    private HashSet<string> _neverListed = new(StringComparer.CurrentCultureIgnoreCase);

    /// <summary>
    /// An installer's new shortcuts reach Windows' app list (shell:AppsFolder) a few seconds after
    /// the files appear, so a scan right after the folder change can miss them, and no further
    /// change comes to trigger another. While a shortcut file is there that the scan didn't
    /// return, scan again a few times, further apart each time. Shortcuts that were already missing
    /// before the change don't count.
    /// </summary>
    private void CheckForLateShortcuts(List<AppRecord> records, Dictionary<string, string> shortcutFolders)
    {
        var names = new HashSet<string>(records.Select(r => r.Name), StringComparer.CurrentCultureIgnoreCase);
        var missing = shortcutFolders.Keys.Where(n => !names.Contains(n)).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        if (_lateRetries >= LateRetryDelays.Length)
        {
            _neverListed = missing; // At startup, or after the last retry.
            return;
        }
        if (missing.IsSubsetOf(_neverListed))
            return;
        _rescanTimer.Stop();
        _rescanTimer.Interval = TimeSpan.FromSeconds(LateRetryDelays[_lateRetries++]);
        _rescanTimer.Start();
    }

    /// <summary>Must run on the UI thread. Reuses existing entries so their decoded icons survive.</summary>
    /// <param name="folders">The Start Menu folders (null: keep the last).</param>
    private void Publish(List<AppRecord> records, (Dictionary<string, string> Shortcuts, Dictionary<string, string> FolderNames)? folders)
    {
        static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) => a.Count == b.Count && !a.Except(b).Any();
        var existing = AllApps.ToDictionary(a => a.ParsingName, StringComparer.OrdinalIgnoreCase);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<AppEntry>(records.Count);
        foreach (var record in records)
        {
            if (!seenIds.Add(record.ParsingName))
                continue;
            // The same shortcut can surface under two IDs (e.g. in both the per-user and all-users
            // Start Menu). Like the system Start menu, show one per name + target.
            if (record.TargetPath is { Length: > 0 } target && !seenTargets.Add($"{record.Name}\n{target}"))
                continue;
            entries.Add(existing.TryGetValue(record.ParsingName, out var old) && old.Record == record
                ? old
                : new AppEntry(record));
        }
        entries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

        bool changed = entries.Count != AllApps.Count || !entries.SequenceEqual(AllApps);
        if (folders is { } now && !(Same(now.Shortcuts, _folders.Shortcuts) && Same(now.FolderNames, _folders.FolderNames)))
        {
            _folders = now;
            changed = true;
        }
        AllApps = entries;
        Apps = entries.Where(a => !_hidden.Contains(a.ParsingName)).ToList();
        Listing = BuildListing();
        if (changed)
            Changed?.Invoke();
    }

    public void ScheduleRescan()
    {
        _ui.TryEnqueue(() =>
        {
            _lateRetries = 0; // Something changed: look for late shortcuts afresh.
            _rescanTimer.Interval = TimeSpan.FromSeconds(2);
            _rescanTimer.Stop();
            _rescanTimer.Start();
        });
    }

    private void StartWatching()
    {
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
        ];
        foreach (string root in roots.Where(Directory.Exists))
        {
            var watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                InternalBufferSize = 16 * 1024,
            };
            watcher.Created += (_, _) => ScheduleRescan();
            watcher.Deleted += (_, _) => ScheduleRescan();
            watcher.Renamed += (_, _) => ScheduleRescan();
            watcher.Changed += (_, _) => ScheduleRescan();
            watcher.Error += (_, _) => ScheduleRescan();
            watcher.EnableRaisingEvents = true;
            _watchers.Add(watcher);
        }

        try
        {
            _packages = PackageCatalog.OpenForCurrentUser();
            _packages.PackageInstalling += (_, e) => { if (e.IsComplete) ScheduleRescan(); };
            _packages.PackageUninstalling += (_, e) => { if (e.IsComplete) ScheduleRescan(); };
            _packages.PackageUpdating += (_, e) => { if (e.IsComplete) ScheduleRescan(); };
        }
        catch (Exception ex)
        {
            // Unavailable without package identity on some builds; folder watchers still cover Win32 apps.
            ErrorLog.Write("Watching for Store apps", ex);
        }
    }

    public void Dispose()
    {
        foreach (var watcher in _watchers)
            watcher.Dispose();
        _watchers.Clear();
    }
}
