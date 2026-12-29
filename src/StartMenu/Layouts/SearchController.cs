using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using Doorstep.Controls;
using Doorstep.Search;
using Doorstep.Storage;

namespace Doorstep.Layouts;

/// <summary>
/// Search behaviour for any layout: give it the layout's search box and results view. It runs
/// queries as the text changes, merges in file results, moves the highlight with the arrow keys
/// while typing continues, and tells screen readers what it found.
/// </summary>
internal sealed class SearchController
{
    private readonly MenuContext _context;
    private readonly TextBox _box;
    private readonly SearchResultsView _view;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _fileSearchTimer;

    private List<SearchResult> _results = [];
    private SearchEngine.Instant? _instant;
    private List<SearchResult>? _fileResults;
    private int _generation;
    private bool _selectionMoved;
    private bool? _pendingEnter; // Enter came before the file results did; true for elevated.
    private string? _lastAnnouncement;

    public SearchController(MenuContext context, TextBox box, SearchResultsView view)
    {
        _context = context;
        _box = box;
        _view = view;
        view.Attach(context);
        box.TextChanged += OnTextChanged;

        _fileSearchTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _fileSearchTimer.Interval = TimeSpan.FromMilliseconds(120);
        _fileSearchTimer.IsRepeating = false;
        _fileSearchTimer.Tick += (_, _) => _ = SearchFilesAsync();
    }

    public TextBox Box => _box;

    /// <summary>True while the box has text and results are showing.</summary>
    public bool IsActive { get; private set; }

    /// <summary>Raised when search starts (true) or the box is emptied (false).</summary>
    public event Action<bool>? ActiveChanged;

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        bool active = !string.IsNullOrWhiteSpace(_box.Text);
        if (active != IsActive)
        {
            IsActive = active;
            ActiveChanged?.Invoke(active);
        }
        if (active)
            Run();
    }

    /// <summary>Re-run the current query, e.g. after settings or the app list changed.</summary>
    public void Refresh()
    {
        if (IsActive)
            Run();
    }

    /// <summary>Clear the box and forget pending file searches (on hide).</summary>
    public void Reset()
    {
        _fileSearchTimer.Stop();
        _generation++;
        _pendingEnter = null;
        _lastAnnouncement = null; // The same search is announced again next time.
        _box.Text = string.Empty;
    }

    private bool WaitingForFiles =>
        _fileResults is null && _instant is { } instant && SearchEngine.WantsFiles(instant, _context.S.Search);

    /// <summary>Enter, Up and Down while results show. Returns true if handled.</summary>
    public bool HandleKey(VirtualKey key, bool elevate)
    {
        if (!IsActive)
            return false;
        var list = _view.ResultsList;
        switch (key)
        {
            case VirtualKey.Enter:
                var result = (list.SelectedItem ?? _results.FirstOrDefault()) as SearchResult;
                // Nothing found yet (or only the web search, which files go before): open the
                // first result once the files are in.
                if (WaitingForFiles && !_selectionMoved && result is null or { Kind: ResultKind.Web })
                    _pendingEnter = elevate;
                else if (result is not null)
                    _context.Activate(result, elevate);
                return true;
            case VirtualKey.Down:
            case VirtualKey.Up:
                _pendingEnter = null;
                if (_results.Count > 0)
                {
                    int delta = key == VirtualKey.Down ? 1 : -1;
                    list.SelectedIndex = Math.Clamp(list.SelectedIndex + delta, 0, _results.Count - 1);
                    list.ScrollIntoView(list.SelectedItem);
                    _selectionMoved = true;
                }
                return true;
        }
        return false;
    }

    /// <summary>
    /// In-memory results show at once; file results from the index follow after a short pause in
    /// typing and are merged in without moving the highlight.
    /// </summary>
    private void Run()
    {
        try
        {
            _generation++;
            var s = _context.S;
            var settingsApp = _context.Catalog.Find("windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel");
            _instant = SearchEngine.RunInstant(_box.Text, _context.Catalog.Apps, _context.State.LaunchCount, s.Search, settingsApp);
            _fileResults = null;
            _selectionMoved = false;
            _pendingEnter = null;
            Show();

            _fileSearchTimer.Stop();
            if (SearchEngine.WantsFiles(_instant, s.Search))
                _fileSearchTimer.Start();
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Search", ex);
        }
    }

    private async Task SearchFilesAsync()
    {
        int generation = _generation;
        if (_instant is not { } instant)
            return;
        List<SearchResult>? files = null;
        try
        {
            files = await _context.Search.SearchFilesAsync(instant.Query, _context.S.Search.MaxFileResults);
        }
        catch (OperationCanceledException)
        {
            return; // Superseded by a newer query.
        }
        catch (Exception ex)
        {
            ErrorLog.Write("File search", ex);
        }
        if (generation != _generation || !IsActive)
            return;
        _fileResults = files ?? [];
        Show();
        if (_pendingEnter is { } elevate)
        {
            _pendingEnter = null;
            HandleKey(VirtualKey.Enter, elevate);
        }
    }

    private void Show()
    {
        try
        {
            if (_instant is not { } instant)
                return;

            var list = _view.ResultsList;
            string? keepKey = _selectionMoved && list.SelectedItem is SearchResult current ? current.Key : null;
            var groups = SearchEngine.Compose(instant, _fileResults);
            _results = groups.SelectMany(g => g).ToList();
            int index = keepKey is null ? 0 : Math.Max(0, _results.FindIndex(r => r.Key == keepKey));

            bool waitingForFiles = WaitingForFiles;
            string emptyText = waitingForFiles ? string.Empty : $"No results for “{instant.Query}”.";
            _view.Show(groups, index, _results.Count, emptyText);

            if (!waitingForFiles)
                Announce(_results.Count == 0 ? emptyText
                    : _results.Count == 1 ? $"1 result. {_results[0].AutomationName}"
                    : $"{_results.Count} results. Best match: {_results[0].AutomationName}");
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Search results", ex);
        }
    }

    /// <summary>Tells screen readers what search found, without moving focus out of the box.</summary>
    private void Announce(string text)
    {
        if (text == _lastAnnouncement)
            return;
        _lastAnnouncement = text;
        var peer = FrameworkElementAutomationPeer.FromElement(_box) ?? FrameworkElementAutomationPeer.CreatePeerForElement(_box);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.ImportantMostRecent, text, "Doorstep.SearchResults");
    }
}
