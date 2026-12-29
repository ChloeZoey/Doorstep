using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using Doorstep.Apps;
using Doorstep.Search;
using Doorstep.Settings;

namespace Doorstep.Layouts;

/// <summary>Inspired by the Windows XP Start menu, in Windows 11 materials.</summary>
public sealed partial class WindowsXPLayout : UserControl, IStartLayout
{
    private const int MostUsedCount = 6;

    private readonly MenuContext _context;
    private readonly SearchController _search;
    private readonly ProgramsTree _programs = new();
    private readonly CascadeMenu _allPrograms;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _allProgramsHover;
    private bool _detached;
    private Brush? _barBrush;

    internal WindowsXPLayout(MenuContext context)
    {
        _context = context;
        InitializeComponent();

        PinnedList.ItemsSource = context.Pinned;
        context.Pinned.CollectionChanged += OnPinnedChanged;
        context.AppsChanged += OnAppsChanged;
        context.UserLoaded += ShowUser;

        _search = new SearchController(context, SearchBoxElement, SearchView);
        _search.ActiveChanged += _ => UpdatePanes();

        // All programs cascades out to the side, as XP's did, in columns when it's long. Like
        // XP it also opens when the pointer rests on it.
        _allPrograms = new CascadeMenu(context);
        AllProgramsButton.Click += (_, _) => ShowAllPrograms();
        _allProgramsHover = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _allProgramsHover.Interval = TimeSpan.FromMilliseconds(400);
        _allProgramsHover.IsRepeating = false;
        _allProgramsHover.Tick += (_, _) => { if (!_allPrograms.IsOpen) ShowAllPrograms(); };
        AllProgramsButton.PointerEntered += (_, _) => _allProgramsHover.Start();
        AllProgramsButton.PointerExited += (_, _) => _allProgramsHover.Stop();

        SignOutButton.Flyout = context.UserMenu(FlyoutPlacementMode.TopEdgeAlignedRight);
        PowerButton.Flyout = context.PowerMenu(FlyoutPlacementMode.TopEdgeAlignedRight);

        context.AttachDrag(PinnedList, reorders: true);
        context.AttachFolderDrop(PinnedList);
        context.AttachDrag(RecentList);
        Windows7Layout.AttachNameTips(PinnedList);
        Windows7Layout.AttachNameTips(RecentList);
        BuildLinks();
        ApplySettings();
        ShowUser();
        OnPinnedChanged(null, null);
        _ = RebuildTreeAsync();
    }

    public FrameworkElement View => this;
    public TextBox SearchBox => SearchBoxElement;
    public FrameworkElement? BottomControls => SearchView.Visibility == Visibility.Visible ? FooterBar : AllProgramsButton;

    public void Detach()
    {
        _detached = true;
        _context.Pinned.CollectionChanged -= OnPinnedChanged;
        _context.AppsChanged -= OnAppsChanged;
        _context.UserLoaded -= ShowUser;
        _search.Reset();
    }

    public void OnShowing()
    {
        RefreshMostUsed();
        SearchBoxElement.Focus(FocusState.Programmatic);
    }

    public void Reset(StartPage startPage)
    {
        _search.Reset();
        _allProgramsHover.Stop();
        _allPrograms.Close();
        UpdatePanes();
        ProgramsScroller.ChangeView(null, 0, null, disableAnimation: true);
        PlacesScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    public bool HandleEscape() => false;

    public void ApplySettings()
    {
        // Accent tint colors the bars, like XP's; otherwise they're a quiet layer.
        bool tint = _context.S.Layout.AccentTint;
        _barBrush ??= HeaderBar.Background;
        HeaderTint.Visibility = FooterTint.Visibility = tint ? Visibility.Visible : Visibility.Collapsed;
        HeaderBar.Background = FooterBar.Background = tint ? null : _barBrush;
        _search.Refresh();
    }

    public void SetStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------------------------------------------------------------------------------------------
    // Programs
    // ---------------------------------------------------------------------------------------------

    private void UpdatePanes()
    {
        bool searching = _search.IsActive;
        SearchView.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        BodyGrid.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnPinnedChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs? e)
    {
        PinnedDivider.Visibility = _context.Pinned.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshMostUsed();
    }

    private void RefreshMostUsed()
    {
        var used = _context.MostUsed(MostUsedCount, excludePinned: true);
        if (RecentList.ItemsSource is not List<AppEntry> current || !current.SequenceEqual(used))
            RecentList.ItemsSource = used;
        RecentEmptyText.Visibility = used.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAppsChanged()
    {
        RefreshMostUsed();
        _search.Refresh();
        _ = RebuildTreeAsync();
    }

    private Task RebuildTreeAsync()
    {
        if (!_detached)
            _programs.Build(_context.Catalog.Apps, _context.Catalog.Listing.TreePath, _context.Catalog.Listing.FolderName, _context.Catalog.Listing.FoldersFirst);
        return Task.CompletedTask;
    }

    private void ShowAllPrograms()
    {
        _allProgramsHover.Stop();
        _allPrograms.Show(AllProgramsButton, MenuItems(_programs.Root));
    }

    // Programs then folders, each alphabetical; or folders first, as XP itself had them.
    private List<CascadeItem> MenuItems(ProgramFolder folder)
    {
        var items = new List<CascadeItem>();
        var folders = new List<CascadeItem>();
        foreach (var child in folder.Folders.Values)
        {
            string? path = ProgramsTree.FolderPath(child.RelativePath); // (Other tools isn't on disk.)
            folders.Add(new CascadeItem
            {
                Text = child.Name,
                Glyph = "",
                Children = () => MenuItems(child),
                DragItem = path,
                ContextMenu = path is null ? null : (target, point) => _context.ShowFileMenu(path, isFolder: true, target, point,
                    open: () => _context.OpenShellLocation(path)),
            });
        }
        foreach (var app in folder.Apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            items.Add(new CascadeItem
            {
                Text = app.Name,
                Image = app.Icon,
                Invoke = () => _context.LaunchApp(app),
                DragItem = app,
                ContextMenu = (target, point) => _context.ShowAppMenu(app, target, point),
            });
        }
        if (_context.Catalog.Listing.FoldersFirst)
            items.InsertRange(0, folders);
        else
            items.AddRange(folders);
        return items;
    }

    private void OnAppClick(object sender, ItemClickEventArgs e)
    {
        if (_context.Selection.HandleClick(sender, e))
            return;
        if (e.ClickedItem is AppEntry app)
            _context.LaunchApp(app);
    }

    private void OnPinnedContextRequested(UIElement sender, ContextRequestedEventArgs e) =>
        _context.OnAppContextRequested(e, inPinned: true);

    private void OnAppContextRequested(UIElement sender, ContextRequestedEventArgs e) =>
        _context.OnAppContextRequested(e, inPinned: false);

    private void OnPinnedDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) =>
        _context.State.ReorderPins(_context.Pinned.Select(a => a.ParsingName));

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
        // Down from the box steps into the programs below it.
        if (e.Key == VirtualKey.Down)
        {
            ListView list = PinnedList.Items.Count > 0 ? PinnedList : RecentList;
            if (list.ContainerFromIndex(0) is Control first)
                e.Handled = first.Focus(FocusState.Keyboard);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Places
    // ---------------------------------------------------------------------------------------------

    private void BuildLinks()
    {
        var links = LinksPanel.Children;
        // XP's list, with today's names. The first group is bold, as XP set it apart.
        links.Add(FolderLink("Documents", "", FooterFolder.Documents));
        links.Add(RecentFilesLink());
        links.Add(FolderLink("Pictures", "", FooterFolder.Pictures));
        links.Add(FolderLink("Music", "", FooterFolder.Music));
        links.Add(BoldLink("This PC", "", () => _context.OpenShellLocation("shell:MyComputerFolder")));
        links.Add(ClassicParts.Divider());
        links.Add(ClassicParts.Link("Settings", "", () => _context.OpenUri("ms-settings:")));
        links.Add(ClassicParts.Link("Control Panel", "", () => _context.RunProgram("control.exe")));
        links.Add(ClassicParts.Link("Devices and Printers", "", () => _context.OpenShellLocation("shell:::{A8A91A66-3A7D-4424-8D24-04E180695C7A}")));
        links.Add(ClassicParts.Divider());
        links.Add(ClassicParts.Link("Get Help", "", () => _context.OpenUri("ms-contact-support:")));
        links.Add(ClassicParts.Link("Search", "", () => SearchBoxElement.Focus(FocusState.Keyboard)));
        links.Add(ClassicParts.Link("Run…", "", () => _context.OpenShellLocation("shell:::{2559a1f3-21d7-11d4-bdaf-00c04f60b9f0}")));
    }

    private Button FolderLink(string text, string glyph, FooterFolder folder)
    {
        var link = BoldLink(text, glyph, () => _context.OpenFolder(folder));
        _context.AttachFolder(link, MenuContext.FolderPath(folder));
        return link;
    }

    private static Button BoldLink(string text, string glyph, Action action) =>
        ClassicParts.Link(new TextBlock { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }, glyph, action);

    /// <summary>"My Recent Documents": the files from Recommended, as a menu to the side.</summary>
    private Button RecentFilesLink()
    {
        var text = new TextBlock { Text = "Recent files", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var button = ClassicParts.Link(text, "", () => { });
        if (button.Content is StackPanel content)
            content.Children.Add(new FontIcon { Glyph = "", FontSize = 10, Margin = new Thickness(4, 2, 0, 0) });

        // Like XP's "My Recent Documents": a menu out to the side, which can be right-clicked
        // and dragged from like the rest.
        button.Click += (_, _) => _allPrograms.Show(button, _context.RecentItems(), downward: true);
        return button;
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
            UserPicture.ProfilePicture = new BitmapImage(new Uri(path)) { DecodePixelWidth = 96 };
    }
}
