using Microsoft.UI.Dispatching;
using Doorstep.Apps;
using Doorstep.Native;
using Doorstep.Settings;
using Doorstep.Storage;

namespace Doorstep.Search;

/// <summary>
/// The Recommended list: recently opened files (the Windows Recent Items folder) and newly
/// installed apps, newest first. Refreshes when Recent Items changes, so it's ready before the
/// menu opens.
/// </summary>
internal sealed class RecommendedService : IDisposable
{
    private readonly ShellWorker _worker;
    private readonly AppCatalog _catalog;
    private readonly StateStore _state;
    private readonly SettingsService _settings;
    private readonly DispatcherQueueTimer _debounce;
    private readonly FileSystemWatcher? _watcher;
    private List<SearchResult> _recentFiles = [];

    public RecommendedService(ShellWorker worker, AppCatalog catalog, StateStore state, SettingsService settings,
        DispatcherQueue dispatcher)
    {
        _worker = worker;
        _catalog = catalog;
        _state = state;
        _settings = settings;

        _debounce = dispatcher.CreateTimer();
        _debounce.Interval = TimeSpan.FromSeconds(1);
        _debounce.IsRepeating = false;
        _debounce.Tick += (_, _) => _ = RefreshFilesAsync();

        string recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        if (Directory.Exists(recent))
        {
            _watcher = new FileSystemWatcher(recent, "*.lnk")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
            };
            FileSystemEventHandler changed = (_, _) => dispatcher.TryEnqueue(ScheduleRefresh);
            _watcher.Created += changed;
            _watcher.Changed += changed;
            _watcher.Deleted += changed;
            _watcher.EnableRaisingEvents = true;
        }

        _catalog.Changed += Rebuild;
        _settings.Changed += _ => _ = RefreshFilesAsync();
    }

    public IReadOnlyList<SearchResult> Items { get; private set; } = [];

    /// <summary>
    /// Windows' "Show recently opened items in Start, Jump Lists, and File Explorer" is off, so
    /// Windows keeps no recent files to show.
    /// </summary>
    public bool WindowsTrackingOff { get; private set; }

    private static bool ReadTrackingOff()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        return key?.GetValue("Start_TrackDocs") is int value && value == 0;
    }

    public event Action? Changed;

    public void ScheduleRefresh()
    {
        _debounce.Stop();
        _debounce.Start();
    }

    /// <summary>Re-reads Recent Items on the shell worker, then rebuilds the list.</summary>
    public async Task RefreshFilesAsync()
    {
        var options = _settings.Current.Recommended;
        WindowsTrackingOff = ReadTrackingOff();
        if (!options.RecentFiles)
        {
            _recentFiles = [];
            Rebuild();
            return;
        }

        // Ask for extra so items removed from the list don't leave it short.
        var hidden = new HashSet<string>(_state.State.HiddenRecommended, StringComparer.OrdinalIgnoreCase);
        int want = options.Count;
        try
        {
            _recentFiles = await _worker.Run(() => FilesNative.Recent(want + Math.Min(hidden.Count, 40))
                .Where(hit => !hidden.Contains(hit.Path))
                .Take(want)
                .Select(hit => SearchEngine.ToResult(hit, hit.Time is { } t ? SearchEngine.RelativeTime(t) : string.Empty))
                .ToList(), lane: "recent");
        }
        catch (OperationCanceledException)
        {
            return; // A newer refresh is queued.
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Recent files failed: {ex}");
            _recentFiles = [];
        }
        Rebuild();
    }

    /// <summary>Merges new apps and recent files. UI thread.</summary>
    public void Rebuild()
    {
        var options = _settings.Current.Recommended;
        _state.TrackFirstSeen(_catalog.Apps);

        var items = new List<SearchResult>();
        if (options.NewApps)
        {
            var cutoff = DateTime.UtcNow.AddDays(-options.NewAppDays);
            foreach (var app in _catalog.Apps)
            {
                if (_state.FirstSeen(app) is { } seen && seen > cutoff && _state.LaunchCount(app) == 0 &&
                    !_state.IsHiddenFromRecommended(app.ParsingName))
                {
                    items.Add(new SearchResult
                    {
                        Kind = ResultKind.App,
                        Title = app.Name,
                        Subtitle = "Recently added",
                        App = app,
                        Time = seen,
                    });
                }
            }
        }
        items.AddRange(_recentFiles.Where(f => f.Path is null || !_state.IsHiddenFromRecommended(f.Path)));

        Items = items
            .OrderByDescending(i => i.Time ?? DateTime.MinValue)
            .Take(options.Count)
            .ToList();
        Changed?.Invoke();
    }

    public void Hide(SearchResult item)
    {
        string? key = item.App?.ParsingName ?? item.Path;
        if (key is null)
            return;
        _state.HideFromRecommended(key);
        _recentFiles.Remove(item);
        Rebuild();
        ScheduleRefresh(); // Backfill from further down the recent list.
    }

    public void Dispose() => _watcher?.Dispose();
}
