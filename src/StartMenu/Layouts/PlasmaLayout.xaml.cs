using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using Doorstep.Apps;
using Doorstep.Search;
using Doorstep.Settings;

namespace Doorstep.Layouts;

/// <summary>An entry in the Plasma layout's side list: a category or a kind of place.</summary>
public sealed partial class SideEntry
{
    internal SideEntry(string name, string glyph, Func<object> content)
    {
        Name = name;
        Glyph = glyph;
        Content = content;
    }

    public string Name { get; }
    public string Glyph { get; }

    /// <summary>What it shows: the favorites grid marker, a list of apps, or a list of places.</summary>
    internal Func<object> Content { get; }

    public override string ToString() => Name;
}

/// <summary>Inspired by KDE Plasma's application launcher (Kickoff), in Windows 11 materials.</summary>
public sealed partial class PlasmaLayout : UserControl, IStartLayout
{
    private const int FrequentCount = 12;
    private static readonly object FavoritesMarker = new();

    private readonly MenuContext _context;
    private readonly SearchController _search;
    private readonly ProgramsTree _programs = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _hoverTimer;
    private List<SideEntry> _applications = [];
    private List<SideEntry> _places = [];
    private SideEntry? _hoverEntry;
    private bool _detached;

    internal PlasmaLayout(MenuContext context)
    {
        _context = context;
        InitializeComponent();

        FavoritesGrid.ItemsSource = context.Pinned;
        context.Pinned.CollectionChanged += OnPinnedChanged;
        context.AppsChanged += OnAppsChanged;
        context.UserLoaded += ShowUser;
        context.Recommended.Changed += OnRecommendedChanged;

        _search = new SearchController(context, SearchBoxElement, SearchView);
        _search.ActiveChanged += _ => UpdatePanes();

        // Plasma switches category as the pointer rests on one.
        _hoverTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(180);
        _hoverTimer.IsRepeating = false;
        _hoverTimer.Tick += (_, _) =>
        {
            if (_hoverEntry is { } entry && SideList.SelectedItem != entry)
                SideList.SelectedItem = entry;
        };

        LeaveButton.Flyout = context.UserMenu(FlyoutPlacementMode.TopEdgeAlignedRight);
        PowerButton.Flyout = context.PowerMenu(FlyoutPlacementMode.TopEdgeAlignedRight);

        context.AttachDrag(FavoritesGrid, reorders: true);
        context.AttachFolderDrop(FavoritesGrid);
        context.AttachDrag(AppList);
        context.AttachDrag(PlacesList);
        Windows7Layout.AttachNameTips(AppList);
        Windows7Layout.AttachNameTips(PlacesList);

        BuildSideEntries();
        ApplySettings();
        ShowUser();
        ShowTab(places: false);
        _ = RebuildTreeAsync();
    }

    public FrameworkElement View => this;
    public TextBox SearchBox => SearchBoxElement;
    public FrameworkElement? BottomControls => BottomBar;

    public void Detach()
    {
        _detached = true;
        _context.Pinned.CollectionChanged -= OnPinnedChanged;
        _context.AppsChanged -= OnAppsChanged;
        _context.UserLoaded -= ShowUser;
        _context.Recommended.Changed -= OnRecommendedChanged;
        _hoverTimer.Stop();
        _search.Reset();
    }

    public void OnShowing() => SearchBoxElement.Focus(FocusState.Programmatic);

    public void Reset(StartPage startPage)
    {
        _search.Reset();
        _hoverTimer.Stop();
        ShowTab(places: false);
        UpdatePanes();
        if (_context.Pinned.Count > 0)
            FavoritesGrid.ScrollIntoView(_context.Pinned[0]);
    }

    /// <summary>Escape steps back to Favorites before closing.</summary>
    public bool HandleEscape()
    {
        bool atHome = ApplicationsTab.IsSelected && SideList.SelectedIndex == 0;
        if (atHome)
            return false;
        ShowTab(places: false);
        return true;
    }

    public void ApplySettings()
    {
        MenuTint.Visibility = _context.S.Layout.AccentTint ? Visibility.Visible : Visibility.Collapsed;
        AppEntry.LargeIconSize = 48;
        _context.UseIconSize(AppEntry.LargeIconSize);
        _search.Refresh();
    }

    public void SetStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------------------------------------------------------------------------------------------
    // Side list and content
    // ---------------------------------------------------------------------------------------------

    private void BuildSideEntries()
    {
        _applications =
        [
            new SideEntry("Favorites", "", () => FavoritesMarker),
            new SideEntry("All Applications", "", () => _context.Catalog.Listing.InOrder.ToList()),
        ];
        var byCategory = _context.Catalog.Listing.InOrder
            .GroupBy(app => AppCategories.Of(app, _context.Catalog.Listing.FolderOf(app)))
            .ToDictionary(g => g.Key, g => g.ToList());
        foreach (var category in AppCategories.All)
        {
            if (byCategory.TryGetValue(category, out var apps))
                _applications.Add(new SideEntry(category.Name, category.Glyph, () => apps));
        }

        _places =
        [
            new SideEntry("Computer", "", ComputerPlaces),
            new SideEntry("History", "", History),
            new SideEntry("Frequently Used", "", () => _context.MostUsed(FrequentCount, excludePinned: false)),
        ];
    }

    private void ShowTab(bool places)
    {
        if (places != PlacesTab.IsSelected)
            (places ? PlacesTab : ApplicationsTab).IsSelected = true;
        var entries = places ? _places : _applications;
        if (SideList.ItemsSource != entries)
            SideList.ItemsSource = entries;
        SideList.SelectedIndex = 0;
        ShowContent(entries[0]);
    }

    private void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) =>
        ShowTab(places: PlacesTab.IsSelected);

    private void OnSideSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SideList.SelectedItem is SideEntry entry)
            ShowContent(entry);
    }

    private void OnSideItemClick(object sender, ItemClickEventArgs e)
    {
        _hoverTimer.Stop();
        if (e.ClickedItem is SideEntry entry)
            SideList.SelectedItem = entry;
    }

    private void OnSidePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SideEntry entry })
        {
            _hoverEntry = entry;
            _hoverTimer.Start();
        }
    }

    private void OnSidePointerExited(object sender, PointerRoutedEventArgs e) => _hoverTimer.Stop();

    private void ShowContent(SideEntry entry)
    {
        object content = entry.Content();
        bool favorites = content == FavoritesMarker;
        var apps = content as List<AppEntry>;
        var places = content as List<SearchResult>;

        FavoritesGrid.Visibility = favorites ? Visibility.Visible : Visibility.Collapsed;
        FavoritesEmptyText.Visibility = favorites && _context.Pinned.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AppList.Visibility = apps is not null ? Visibility.Visible : Visibility.Collapsed;
        PlacesList.Visibility = places is not null ? Visibility.Visible : Visibility.Collapsed;
        PlacesEmptyText.Visibility = places is { Count: 0 } ? Visibility.Visible : Visibility.Collapsed;

        // In the order given (tools after the rest). A new list each time, so it starts at the top.
        if (apps is not null)
            AppList.ItemsSource = apps.ToList();
        if (places is not null)
        {
            PlacesList.ItemsSource = places;
            PlacesEmptyText.Text = entry.Name == "History" && _context.Recommended.WindowsTrackingOff
                ? "Windows isn't keeping a list of recent files. Turn it on in Settings > Personalization > Start."
                : "Nothing here yet.";
        }
    }

    private List<SearchResult> ComputerPlaces()
    {
        var places = new List<SearchResult>();
        void Add(string title, string glyph, string? path, string subtitle = "")
        {
            if (!string.IsNullOrEmpty(path))
                places.Add(new SearchResult { Kind = ResultKind.Folder, Title = title, Subtitle = subtitle.Length > 0 ? subtitle : path, Path = path, Glyph = glyph });
        }
        Add("Home", "", MenuContext.FolderPath(FooterFolder.PersonalFolder));
        Add("Desktop", "", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Add("Documents", "", MenuContext.FolderPath(FooterFolder.Documents));
        Add("Downloads", "", MenuContext.FolderPath(FooterFolder.Downloads));
        Add("Music", "", MenuContext.FolderPath(FooterFolder.Music));
        Add("Pictures", "", MenuContext.FolderPath(FooterFolder.Pictures));
        Add("Videos", "", MenuContext.FolderPath(FooterFolder.Videos));
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady))
        {
            string label, free;
            try
            {
                label = string.IsNullOrEmpty(drive.VolumeLabel) ? "Local Disk" : drive.VolumeLabel;
                // In GB as Explorer counts them (1024³ bytes).
                free = $"{drive.AvailableFreeSpace / 1073741824.0:0.#} GB free of {drive.TotalSize / 1073741824.0:0.#} GB";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue; // Taken out just now, or it can't be read.
            }
            Add($"{label} ({drive.Name.TrimEnd('\\')})", drive.DriveType == DriveType.Removable ? "" : "", drive.RootDirectory.FullName, free);
        }
        return places;
    }

    private List<SearchResult> History() =>
        _context.Recommended.Items.Where(r => r.Kind is ResultKind.File or ResultKind.Folder).ToList();

    private void OnRecommendedChanged()
    {
        if (PlacesTab.IsSelected && SideList.SelectedItem is SideEntry { Name: "History" } entry)
            ShowContent(entry);
    }

    private void UpdatePanes()
    {
        bool searching = _search.IsActive;
        SearchView.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        BodyGrid.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnPinnedChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs? e)
    {
        if (FavoritesGrid.Visibility == Visibility.Visible)
            FavoritesEmptyText.Visibility = _context.Pinned.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAppsChanged()
    {
        _search.Refresh();
        _ = RebuildTreeAsync();
    }

    /// <summary>The Start menu folders help place apps no name gives away.</summary>
    private async Task RebuildTreeAsync()
    {
        await Task.CompletedTask;
        if (_detached)
            return;
        _programs.Build(_context.Catalog.Apps, _context.Catalog.Listing.TreePath, _context.Catalog.Listing.FolderName, _context.Catalog.Listing.FoldersFirst);

        string? selected = (SideList.SelectedItem as SideEntry)?.Name;
        bool onPlaces = PlacesTab.IsSelected;
        BuildSideEntries();
        if (onPlaces)
            return;
        SideList.ItemsSource = _applications;
        var again = _applications.FirstOrDefault(e => e.Name == selected) ?? _applications[0];
        SideList.SelectedItem = again;
        ShowContent(again);
    }

    // ---------------------------------------------------------------------------------------------
    // Items
    // ---------------------------------------------------------------------------------------------

    private void OnAppClick(object sender, ItemClickEventArgs e)
    {
        if (_context.Selection.HandleClick(sender, e))
            return;
        if (e.ClickedItem is AppEntry app)
            _context.LaunchApp(app);
    }

    private void OnFavoriteContextRequested(UIElement sender, ContextRequestedEventArgs e) =>
        _context.OnAppContextRequested(e, inPinned: true);

    private void OnAppContextRequested(UIElement sender, ContextRequestedEventArgs e) =>
        _context.OnAppContextRequested(e, inPinned: false);

    private void OnFavoritesDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) =>
        _context.State.ReorderPins(_context.Pinned.Select(a => a.ParsingName));

    private void OnPlaceClick(object sender, ItemClickEventArgs e)
    {
        if (_context.Selection.HandleClick(sender, e))
            return;
        if (e.ClickedItem is not SearchResult place)
            return;
        if (place.Kind == ResultKind.Folder && place.Path is { } path)
            _context.OpenShellLocation(path);
        else
            _context.Activate(place);
    }

    private void OnPlaceContextRequested(UIElement sender, ContextRequestedEventArgs e) =>
        _context.OnResultContextRequested(e, inRecommended: false);

    private void OnLockClick(object sender, RoutedEventArgs e)
    {
        _context.Hide();
        Doorstep.Shell.Power.Lock();
    }

    private void ShowUser()
    {
        if (_context.User is not { } user)
        {
            UserName.Text = Environment.UserName;
            return;
        }
        UserName.Text = user.DisplayName;
        UserPicture.DisplayName = user.DisplayName;
        if (user.PicturePath is { } path && UserPicture.ProfilePicture is null)
            UserPicture.ProfilePicture = new BitmapImage(new Uri(path)) { DecodePixelWidth = 72 };
    }

    // ---------------------------------------------------------------------------------------------
    // Search
    // ---------------------------------------------------------------------------------------------

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e) =>
        SearchGlyph.Visibility = SearchBoxElement.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnSearchPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_search.IsActive)
        {
            bool elevate = Windows11Layout.IsDown(VirtualKey.Control) && Windows11Layout.IsDown(VirtualKey.Shift);
            e.Handled = _search.HandleKey(e.Key, elevate);
            return;
        }
        if (e.Key != VirtualKey.Down)
            return;
        ListViewBase list = FavoritesGrid.Visibility == Visibility.Visible ? FavoritesGrid
            : AppList.Visibility == Visibility.Visible ? AppList : PlacesList;
        if (list.ContainerFromIndex(0) is Control first)
            e.Handled = first.Focus(FocusState.Keyboard);
    }
}
