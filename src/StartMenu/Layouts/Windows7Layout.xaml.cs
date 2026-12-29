using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using Doorstep.Apps;
using Doorstep.Native;
using Doorstep.Search;
using Doorstep.Settings;
using Doorstep.Shell;

namespace Doorstep.Layouts;

/// <summary>Inspired by the Windows 7 Start menu, in Windows 11 materials.</summary>
public sealed partial class Windows7Layout : UserControl, IStartLayout
{
    private const int MostUsedCount = 8;

    private readonly MenuContext _context;
    private readonly SearchController _search;
    private readonly ProgramsTree _programs = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _hoverTimer;
    private AppEntry? _hoverApp;
    private bool _detached;

    internal Windows7Layout(MenuContext context)
    {
        _context = context;
        InitializeComponent();

        PinnedList.ItemsSource = context.Pinned;
        ProgramsList.ItemsSource = _programs.Rows;
        context.Pinned.CollectionChanged += OnPinnedChanged;
        context.AppsChanged += OnAppsChanged;
        context.UserLoaded += ShowUser;

        _search = new SearchController(context, SearchBoxElement, SearchView);
        _search.ActiveChanged += _ => UpdatePanes();
        // In a narrow menu the whole hint would run under the magnifier.
        SearchBoxElement.SizeChanged += (_, e) =>
            SearchBoxElement.PlaceholderText = e.NewSize.Width < 48 + 165 * context.TextScale ? "Search" : "Search programs and files";

        _hoverTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(400); // About Windows 7's hover delay.
        _hoverTimer.IsRepeating = false;
        _hoverTimer.Tick += (_, _) => OnHoverRested();

        ShutDownButton.Flyout = PowerMenu();
        context.AttachDrag(PinnedList, reorders: true);
        context.AttachFolderDrop(PinnedList);
        context.AttachDrag(RecentList);
        context.AttachDrag(ProgramsList);
        context.AttachDrag(JumpList);
        foreach (var list in new ListViewBase[] { PinnedList, RecentList, ProgramsList, JumpList })
            AttachNameTips(list);
        ApplySettings();
        BuildLinks();
        ShowUser();
        OnPinnedChanged(null, null);
        RefreshMostUsed();
        _ = RebuildTreeAsync();
        _ = CheckRecentFilesAsync();
    }

    public FrameworkElement View => this;
    public TextBox SearchBox => SearchBoxElement;
    public FrameworkElement? BottomControls => SearchView.Visibility == Visibility.Visible ? SearchBoxElement : AllProgramsRow;

    public void Detach()
    {
        _detached = true;
        _hoverTimer.Stop();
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
        _hoverTimer.Stop();
        _search.Reset();
        _showingPrograms = false;
        _programs.CollapseAll();
        UpdatePanes();
        ShowLinks();
        HomePane.ChangeView(null, 0, null, disableAnimation: true);
        PlacesScroll.ChangeView(null, 0, null, disableAnimation: true);
        _ = CheckRecentFilesAsync(); // While hidden, so it never slows a search.
    }

    public bool HandleEscape()
    {
        if (JumpPanel.Visibility == Visibility.Visible)
        {
            ShowLinks();
            return true;
        }
        if (_showingPrograms)
        {
            _showingPrograms = false;
            UpdatePanes();
            return true;
        }
        return false;
    }

    public void ApplySettings()
    {
        AeroTint.Visibility = _context.S.Layout.AccentTint ? Visibility.Visible : Visibility.Collapsed;
        _search.Refresh();
    }

    public void SetStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------------------------------------------------------------------------------------------
    // Left panel
    // ---------------------------------------------------------------------------------------------

    private bool _showingPrograms;

    private void UpdatePanes()
    {
        bool searching = _search.IsActive;
        SearchView.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        HomePane.Visibility = !searching && !_showingPrograms ? Visibility.Visible : Visibility.Collapsed;
        ProgramsList.Visibility = !searching && _showingPrograms ? Visibility.Visible : Visibility.Collapsed;
        AllProgramsRow.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;

        AllProgramsText.Text = _showingPrograms ? "Back" : "All programs";
        AllProgramsGlyph.Glyph = _showingPrograms ? "" : "";
        AutomationProperties.SetName(AllProgramsButton, AllProgramsText.Text);
    }

    private void OnAllProgramsClick(object sender, RoutedEventArgs e)
    {
        _showingPrograms = !_showingPrograms;
        UpdatePanes();
        // From the top each time, not where it was scrolled to when the menu was last open.
        if (_showingPrograms && _programs.Rows.Count > 0)
            ProgramsList.ScrollIntoView(_programs.Rows[0]);
        if (_showingPrograms && _context.AnimationsOn)
            Windows11Layout.AnimateIn(ProgramsList, 24);
    }

    private void OnPinnedChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs? e)
    {
        PinnedDivider.Visibility = _context.Pinned.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshMostUsed();
    }

    private void RefreshMostUsed()
    {
        var used = _context.MostUsed(MostUsedCount, excludePinned: true);
        var current = RecentList.ItemsSource as List<AppEntry>;
        if (current is null || !current.SequenceEqual(used))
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
            _programs.Build(_context.Catalog.Apps, _context.Catalog.Listing.TreePathWithToolsFolder, _context.Catalog.Listing.FolderName, _context.Catalog.Listing.FoldersFirst,
            lastFolder: AppListing.ToolsSection);
        return Task.CompletedTask;
    }

    private void OnAppClick(object sender, ItemClickEventArgs e)
    {
        if (_context.Selection.HandleClick(sender, e))
            return;
        if (e.ClickedItem is AppEntry app)
            _context.LaunchApp(app);
    }

    private void OnProgramRowClick(object sender, ItemClickEventArgs e)
    {
        if (_context.Selection.HandleClick(sender, e))
            return;
        if (e.ClickedItem is not ProgramRow row)
            return;
        if (row.IsFolder)
            ToggleFolder(row);
        else if (row.App is { } app)
            _context.LaunchApp(app);
    }

    private void ToggleFolder(ProgramRow row)
    {
        var (start, count) = _programs.Toggle(row);
        if (count > 0 && _context.AnimationsOn)
            FadeInRows(start, count);
    }

    /// <summary>
    /// Left and Right as in any tree: Right opens a folder; Left closes it, or on anything else
    /// goes to the folder it's in.
    /// </summary>
    private void OnProgramsPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Left or VirtualKey.Right) ||
            FocusManager.GetFocusedElement(XamlRoot) is not Microsoft.UI.Xaml.Controls.Primitives.SelectorItem { Content: ProgramRow row })
            return;
        e.Handled = true;
        bool open = row.Folder?.Expanded == true;
        if (e.Key == VirtualKey.Right ? row.IsFolder && !open : open)
            ToggleFolder(row);
        else if (e.Key == VirtualKey.Left &&
            _programs.Rows.Take(_programs.Rows.IndexOf(row)).LastOrDefault(r => r.Depth < row.Depth) is { } parent)
            FocusItem(ProgramsList, parent);
    }

    /// <summary>Focuses an item even if it's scrolled out of view, where it has no container yet.</summary>
    private static bool FocusItem(ListViewBase list, object item)
    {
        list.ScrollIntoView(item);
        list.UpdateLayout();
        return list.ContainerFromItem(item) is Control container && container.Focus(FocusState.Keyboard);
    }

    /// <summary>
    /// Names too long for their row (the TextBlock called NameText) show whole in a tooltip. For
    /// the XP and Plasma lists too.
    /// </summary>
    internal static void AttachNameTips(ListViewBase list) => list.ContainerContentChanging += (_, args) =>
    {
        if (args.InRecycleQueue || args.ItemContainer.ContentTemplateRoot is not FrameworkElement root ||
            root.FindName("NameText") is not TextBlock name)
            return;
        // Rows are used again for other items as the list scrolls: add the handler once only, and
        // keep the tooltip right for a name that's cut off like the one before, which raises nothing.
        name.IsTextTrimmedChanged -= OnNameTrimmedChanged;
        name.IsTextTrimmedChanged += OnNameTrimmedChanged;
        if (ToolTipService.GetToolTip(name) is not null)
            ToolTipService.SetToolTip(name, args.Item switch
            {
                AppEntry app => app.Name,
                ProgramRow row => row.Name,
                SearchResult result => result.Title,
                _ => null,
            });
    };

    private static void OnNameTrimmedChanged(TextBlock name, IsTextTrimmedChangedEventArgs args) =>
        ToolTipService.SetToolTip(name, name.IsTextTrimmed ? name.Text : null);

    /// <summary>Opacity only, so nothing in a row can move out of line while it plays.</summary>
    private void FadeInRows(int start, int count)
    {
        ProgramsList.UpdateLayout();
        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        for (int i = start; i < start + count; i++)
        {
            if (ProgramsList.ContainerFromIndex(i) is not UIElement container)
                continue; // Below the visible area; not created yet.
            container.Opacity = 0;
            var fade = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(140),
                BeginTime = TimeSpan.FromMilliseconds(Math.Min(i - start, 8) * 12),
            };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(fade, container);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fade, "Opacity");
            storyboard.Children.Add(fade);
        }
        storyboard.Completed += (_, _) =>
        {
            // Containers get recycled; leave none half-faded.
            for (int i = start; i < start + count; i++)
                if (ProgramsList.ContainerFromIndex(i) is UIElement container)
                    container.Opacity = 1;
        };
        storyboard.Begin();
    }

    private void OnPinnedContextRequested(UIElement sender, ContextRequestedEventArgs e) =>
        _context.OnAppContextRequested(e, inPinned: true);

    private void OnAppContextRequested(UIElement sender, ContextRequestedEventArgs e) =>
        _context.OnAppContextRequested(e, inPinned: false);

    private void OnProgramsContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        // Rows carry a ProgramRow; the shared menu wants the app. (Match the base SelectorItem:
        // under NativeAOT the item can come back typed as that rather than ListViewItem.)
        var row = e.OriginalSource switch
        {
            Microsoft.UI.Xaml.Controls.Primitives.SelectorItem { Content: ProgramRow r } => r,
            FrameworkElement { DataContext: ProgramRow r } => r,
            _ => null,
        };
        if (row?.Folder is { } folder)
        {
            // A Start menu folder: the folder's own menu, as Windows 7 had ("Open", "Explore").
            e.Handled = true;
            var target = (FrameworkElement)e.OriginalSource;
            Windows.Foundation.Point? point = e.TryGetPosition(target, out var p) ? p : null;
            if (ProgramsTree.FolderPath(folder.RelativePath) is { } path) // (Tools and the like aren't on disk.)
                _context.ShowFileMenu(path, isFolder: true, target, point, open: () => _context.OpenShellLocation(path));
            return;
        }
        if (row?.App is null)
            return;
        _context.OnAppContextRequested(e, inPinned: false, row.App);
    }

    private void OnPinnedDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) =>
        _context.State.ReorderPins(_context.Pinned.Select(a => a.ParsingName));

    // The box's own clear button takes the glyph's place once there's text.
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
        // The box is at the bottom: Up steps into the list above it.
        if (e.Key == VirtualKey.Up)
        {
            ListView list = _showingPrograms ? ProgramsList : RecentList.Items.Count > 0 ? RecentList : PinnedList;
            if (list.Items.Count > 0)
                e.Handled = FocusItem(list, list.Items[^1]);
        }
    }

    /// <summary>Right arrow on a program opens its recent files, like Windows 7.</summary>
    private void OnAppListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Right)
            return;
        if (FocusManager.GetFocusedElement(XamlRoot) is Microsoft.UI.Xaml.Controls.Primitives.SelectorItem { Content: AppEntry app })
        {
            e.Handled = true;
            _ = ShowJumpListAsync(app, focus: true);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Right column: links, or the hovered program's recent files
    // ---------------------------------------------------------------------------------------------

    private AppEntry? _jumpApp; // The program whose recent files are showing.

    private void OnAppRowPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AppEntry app } && app != _hoverApp)
        {
            _hoverApp = app;
            _hoverTimer.Stop();
            _hoverTimer.Start();
        }
    }

    private void OnAppRowPointerExited(object sender, PointerRoutedEventArgs e)
    {
        var row = (FrameworkElement)sender;
        var at = e.GetCurrentPoint(row).Position;
        if (at.X >= 0 && at.Y >= 0 && at.X < row.ActualWidth && at.Y < row.ActualHeight)
            return; // Only onto the arrow in the row.
        _hoverApp = null;
        LeaveProgram();
    }

    private void OnProgramsPanelPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (_hoverApp is null)
            LeaveProgram();
    }

    /// <summary>
    /// The pointer is on nothing with recent files: if it stays in this panel, the links come
    /// back, after the same pause (which leaves time to cross over to the files).
    /// </summary>
    private void LeaveProgram()
    {
        _hoverTimer.Stop();
        if (_jumpApp is not null)
            _hoverTimer.Start();
    }

    private void OnHoverRested()
    {
        if (_hoverApp is null)
            ShowLinks();
        else if (_hoverApp != _jumpApp)
            _ = ShowJumpListAsync(_hoverApp);
    }

    // Moving into the right column keeps whatever it shows, so you can reach the files.
    private void OnPlacesPointerEntered(object sender, PointerRoutedEventArgs e) => _hoverTimer.Stop();

    private void OnJumpBackClick(object sender, RoutedEventArgs e) => ShowLinks();

    private async Task ShowJumpListAsync(AppEntry? app, bool focus = false)
    {
        if (app is null || !_context.S.Behavior.JumpListsInContextMenu)
            return;
        var items = await _context.LoadJumpListAsync(app, 10, timeoutMs: 600);
        if (_detached || !_context.IsShown || (!focus && app != _hoverApp))
            return;
        app.HasRecentFiles = items.Count > 0;
        app.RecentFilesChecked = Environment.TickCount64;
        if (items.Count == 0)
        {
            ShowLinks();
            return;
        }
        JumpTitle.Text = $"Recent · {app.Name}";
        JumpList.ItemsSource = items;
        _jumpApp = app;
        LinksPanel.Visibility = Visibility.Collapsed;
        JumpPanel.Visibility = Visibility.Visible;
        PlacesScroll.ChangeView(null, 0, null, disableAnimation: true);
        if (focus)
            FocusItem(JumpList, items[0]);
    }

    private void OnRecentArrowClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AppEntry app })
        {
            _hoverTimer.Stop();
            _hoverApp = app;
            _ = ShowJumpListAsync(app);
        }
    }

    private bool _checkingRecentFiles;

    /// <summary>
    /// Finds which listed programs have recent files, for their arrows. Runs on the shell worker,
    /// one app per work item so anything queued meanwhile isn't held up long.
    /// </summary>
    private async Task CheckRecentFilesAsync()
    {
        if (_checkingRecentFiles || _detached || !_context.S.Behavior.JumpListsInContextMenu)
            return;
        _checkingRecentFiles = true;
        try
        {
            long staleBefore = Environment.TickCount64 - 60_000;
            var apps = _context.Pinned.Concat(_context.MostUsed(MostUsedCount, excludePinned: true))
                .Where(a => !a.IsFolder && (a.RecentFilesChecked == 0 || a.RecentFilesChecked < staleBefore))
                .ToList();
            foreach (var app in apps)
            {
                if (_detached || _context.IsShown)
                    break; // Pick up again next time the menu hides.
                string appId = app.Record.Aumid ?? app.ParsingName;
                bool has;
                try
                {
                    has = await _context.Worker.Run(() => FilesNative.JumpList(appId, 1).Count > 0);
                }
                catch
                {
                    has = false;
                }
                app.HasRecentFiles = has;
                app.RecentFilesChecked = Environment.TickCount64;
            }
        }
        finally
        {
            _checkingRecentFiles = false;
        }
    }

    private void ShowLinks()
    {
        var app = _jumpApp;
        var focus = app is not null && _context.IsShown ? JumpPanelFocus() : FocusState.Unfocused;
        _hoverApp = _jumpApp = null;
        JumpPanel.Visibility = Visibility.Collapsed;
        LinksPanel.Visibility = Visibility.Visible;
        if (app is not null)
            PlacesScroll.ChangeView(null, 0, null, disableAnimation: true);
        // The focus was on what just went away: back to the program the files are for.
        if (focus != FocusState.Unfocused && (PinnedList.ContainerFromItem(app) ?? RecentList.ContainerFromItem(app)) is Control row)
            row.Focus(focus);
    }

    /// <summary>How the focus got into the recent files (keyboard, pointer), if that's where it is.</summary>
    private FocusState JumpPanelFocus()
    {
        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        for (var element = focused; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element == JumpPanel)
                return (focused as Control)?.FocusState ?? FocusState.Programmatic;
        return FocusState.Unfocused;
    }

    private void OnJumpContextRequested(UIElement sender, ContextRequestedEventArgs e) =>
        _context.OnResultContextRequested(e, inRecommended: false);

    private void OnJumpItemClick(object sender, ItemClickEventArgs e)
    {
        if (_context.Selection.HandleClick(sender, e))
            return;
        if (e.ClickedItem is SearchResult result)
            _context.Activate(result);
    }

    private TextBlock? _userLinkText;

    private void BuildLinks()
    {
        LinksPanel.Children.Clear();
        // Windows 7's list, with today's names and Fluent icons.
        _userLinkText = new TextBlock { Text = Environment.UserName, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var user = ClassicParts.Link(_userLinkText, "", () => _context.OpenFolder(FooterFolder.PersonalFolder));
        _context.AttachFolder(user, MenuContext.FolderPath(FooterFolder.PersonalFolder));
        LinksPanel.Children.Add(user);
        AddFolderLink("Documents", "", FooterFolder.Documents);
        AddFolderLink("Pictures", "", FooterFolder.Pictures);
        AddFolderLink("Music", "", FooterFolder.Music);
        AddFolderLink("Downloads", "", FooterFolder.Downloads);
        AddDivider();
        AddLink("This PC", "", () => _context.OpenShellLocation("shell:MyComputerFolder"));
        AddLink("Settings", "", () => _context.OpenUri("ms-settings:"));
        AddLink("Control Panel", "", () => _context.RunProgram("control.exe"));
        AddLink("Devices and Printers", "", () => _context.OpenShellLocation("shell:::{A8A91A66-3A7D-4424-8D24-04E180695C7A}"));
        AddDivider();
        AddLink("Run…", "", () => _context.OpenShellLocation("shell:::{2559a1f3-21d7-11d4-bdaf-00c04f60b9f0}"));
    }

    private void AddLink(string text, string glyph, Action action) =>
        LinksPanel.Children.Add(ClassicParts.Link(text, glyph, action));

    private void AddFolderLink(string text, string glyph, FooterFolder folder)
    {
        var link = ClassicParts.Link(text, glyph, () => _context.OpenFolder(folder));
        _context.AttachFolder(link, MenuContext.FolderPath(folder));
        LinksPanel.Children.Add(link);
    }

    private void AddDivider() => LinksPanel.Children.Add(ClassicParts.Divider());
    private void ShowUser()
    {
        if (_context.User is not { } user)
            return;
        UserPicture.DisplayName = user.DisplayName;
        if (_userLinkText is not null)
            ClassicParts.Rename(_userLinkText, user.DisplayName);

        if (user.PicturePath is { } path && UserPicture.ProfilePicture is null)
            UserPicture.ProfilePicture = new BitmapImage(new Uri(path)) { DecodePixelWidth = 128 };
    }

    // ---------------------------------------------------------------------------------------------
    // Shut down
    // ---------------------------------------------------------------------------------------------

    private void OnShutDownClick(SplitButton sender, SplitButtonClickEventArgs args)
    {
        _context.Hide();
        Power.ShutDown();
    }

    /// <summary>The arrow next to Shut down, as in Windows 7.</summary>
    private MenuFlyout PowerMenu()
    {
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedRight };
        menu.Items.Add(MenuContext.MenuItem("Sign out", "", () => { _context.Hide(); Power.SignOut(); }));
        menu.Items.Add(MenuContext.MenuItem("Lock", "", () => { _context.Hide(); Power.Lock(); }));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuContext.MenuItem("Restart", "", () => { _context.Hide(); Power.Restart(); }));
        if (Power.CanSleep)
            menu.Items.Add(MenuContext.MenuItem("Sleep", "", () => { _context.Hide(); Power.Sleep(); }));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuContext.MenuItem("Start menu settings", "", _context.OpenStartSettings));
        menu.Items.Add(MenuContext.MenuItem("Exit Doorstep", "", () => App.Current.Quit()));
        return menu;
    }
}
