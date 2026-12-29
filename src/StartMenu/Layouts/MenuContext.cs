using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Doorstep.Apps;
using Doorstep.Native;
using Doorstep.Search;
using Doorstep.Settings;
using Doorstep.Shell;
using Doorstep.Storage;

namespace Doorstep.Layouts;

/// <summary>
/// Everything a layout needs that isn't about how it looks: the app data, launching, the shared
/// right-click, account and power menus. One per Start window; layouts come and go.
/// </summary>
internal sealed class MenuContext
{
    private readonly StartWindow _window;

    public MenuContext(StartWindow window, AppCatalog catalog, StateStore state, SettingsService settings,
        SearchEngine search, RecommendedService recommended, ShellWorker worker)
    {
        _window = window;
        Catalog = catalog;
        State = state;
        Settings = settings;
        Search = search;
        Recommended = recommended;
        Worker = worker;
        Selection = new Selection(this);

        Catalog.Changed += OnCatalogChanged;
        State.PinsChanged += RefreshPinned;
        State.PinsChanged += () =>
        {
            if (!_undoableChange)
                DropUndo(); // It would take this newer change back as well.
        };
        OnCatalogChanged();
        _ = LoadUserAsync();
    }

    public AppCatalog Catalog { get; }
    public StateStore State { get; }
    public SettingsService Settings { get; }
    public SearchEngine Search { get; }
    public RecommendedService Recommended { get; }
    public ShellWorker Worker { get; }

    /// <summary>Items picked in one list for bulk changes; see Selection.</summary>
    public Selection Selection { get; }
    public StartSettings S => Settings.Current;

    /// <summary>Our setting, and Windows' own "Animation effects".</summary>
    public bool AnimationsOn => _window.AnimationsOn;
    public double TextScale => _window.TextScale;

    /// <summary>
    /// Call with the biggest icon the style shows, in its own units, when that changes. Checked
    /// again when the menu opens, as it can be on a monitor with other scaling.
    /// </summary>
    public void UseIconSize(double size)
    {
        _iconSize = size;
        CheckIconSize();
    }

    public void CheckIconSize() => Catalog.NeedIcons(_iconSize * _window.Scale);
    private double _iconSize;

    public bool IsShown => _window.IsShown;
    public void Hide() => _window.HideMenu();

    /// <summary>Room on screen around an element, in its own units: see StartWindow.ScreenRoom.</summary>
    public (double Above, double Below, double Full) ScreenRoom(FrameworkElement element) => _window.ScreenRoom(element);
    public (double Left, double Right) ScreenRoomX(FrameworkElement element) => _window.ScreenRoomX(element);

    // ---------------------------------------------------------------------------------------------
    // Data
    // ---------------------------------------------------------------------------------------------

    /// <summary>Pinned apps in order, kept in step with the saved pins.</summary>
    public ObservableCollection<AppEntry> Pinned { get; } = [];

    /// <summary>The app list changed (after a rescan). Pinned is already updated.</summary>
    public event Action? AppsChanged;

    private void OnCatalogChanged()
    {
        if (State.State.Pins is null && Catalog.Apps.Count > 0)
            State.SetDefaultPins(DefaultPins.Resolve(Catalog.Apps)); // Raises PinsChanged.
        RefreshPinned();
        AppsChanged?.Invoke();
    }

    private void RefreshPinned()
    {
        CloseChangedFolder(); // First: closing saves its name, which comes back here.
        var resolved = (State.State.Pins ?? []).Select(ResolvePin).OfType<AppEntry>().ToList();
        if (resolved.SequenceEqual(Pinned))
            return;

        // A pin that changed (a folder's name, apps or icon) is swapped in its place.
        for (int i = 0; i < Pinned.Count; i++)
            if (resolved.Find(a => a.ParsingName == Pinned[i].ParsingName) is { } now && now != Pinned[i])
                Pinned[i] = now;
        Sync(Pinned, resolved);
    }

    /// <summary>
    /// Makes a shown list match <paramref name="wanted"/> by changing only what differs. Cleared
    /// and filled again, it would scroll to its top and lose the keyboard focus.
    /// </summary>
    public static void Sync<T>(ObservableCollection<T> list, IReadOnlyList<T> wanted) where T : class
    {
        var keep = wanted.ToHashSet();
        for (int i = list.Count - 1; i >= 0; i--)
            if (!keep.Contains(list[i]))
                list.RemoveAt(i);
        for (int i = 0; i < wanted.Count; i++)
        {
            int at = i;
            while (at < list.Count && list[at] != wanted[i])
                at++;
            if (at == i && at < list.Count)
                continue;
            if (at < list.Count)
                list.RemoveAt(at); // (Not Move: to a XAML list that's a reset.)
            list.Insert(i, wanted[i]);
        }
        while (list.Count > wanted.Count)
            list.RemoveAt(list.Count - 1);
    }

    // Folder entries are reused while nothing about them changes, so lists don't redraw them.
    private readonly Dictionary<string, (string Key, AppEntry Entry)> _folderEntries = [];

    private AppEntry? ResolvePin(string pin)
    {
        if (!StateStore.IsFolderId(pin))
            return Catalog.Find(pin);
        if (State.Folder(pin) is not { } folder)
            return null;
        var apps = folder.Apps.Select(Catalog.Find).OfType<AppEntry>().ToList();
        if (apps.Count == 0)
            return null;
        string iconPath = FolderIcon.PathFor(apps);
        bool hasIcon = File.Exists(iconPath);
        string key = folder.Name + "\n" + string.Join("|", apps.Select(a => a.ParsingName)) + "\n" + hasIcon;
        if (_folderEntries.TryGetValue(pin, out var cached) && cached.Key == key)
            return cached.Entry;
        var entry = new AppEntry(new AppRecord(folder.Name, pin, null, null, hasIcon ? iconPath : null), apps);
        _folderEntries[pin] = (key, entry);
        if (!hasIcon)
            _ = MakeFolderIconAsync(apps, iconPath);
        return entry;
    }

    private async Task MakeFolderIconAsync(List<AppEntry> apps, string path)
    {
        try
        {
            if (await FolderIcon.EnsureAsync(apps, path))
                RefreshPinned(); // Now with the icon.
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Folder icon", ex);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Pinned folders
    // ---------------------------------------------------------------------------------------------

    private Flyout? _openFolder;
    private AppEntry? _openFolderEntry;

    /// <summary>
    /// Closes the open folder if its apps are no longer the ones it shows (one was unpinned,
    /// hidden or uninstalled, say). A new name alone leaves it open.
    /// </summary>
    private void CloseChangedFolder()
    {
        if (_openFolder is not { IsOpen: true } flyout || _openFolderEntry is not { FolderApps: { } shown } folder)
            return;
        if (ResolvePin(folder.ParsingName)?.FolderApps is { } apps &&
            apps.Select(a => a.ParsingName).SequenceEqual(shown.Select(a => a.ParsingName)))
            return;
        _openFolderEntry = null;
        flyout.Hide();
    }

    /// <summary>Opens a pinned folder over the menu: its apps, and its name to edit.</summary>
    public void OpenPinFolder(AppEntry folder)
    {
        if (folder.FolderApps is not { } apps || _window.Content is not FrameworkElement root)
            return;
        _openFolder?.Hide();

        var name = new TextBox
        {
            Text = folder.Name,
            FontSize = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            MinWidth = 160,
            BorderThickness = new Thickness(0),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            IsTabStop = false, // Until it's open, so the focus starts on the apps.
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, "Folder name");
        string saved = folder.Name;
        void Rename()
        {
            State.RenameFolder(folder.ParsingName, name.Text);
            if (!string.IsNullOrWhiteSpace(name.Text))
                saved = name.Text;
        }
        name.LostFocus += (_, _) => Rename();
        name.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                Rename();
            }
            else if (e.Key == VirtualKey.Escape)
            {
                name.Text = saved; // Drops the edit. (Not handled: Escape closes the folder as well.)
            }
        };

        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, MaximumRowsOrColumns = 4, ItemWidth = 96, ItemHeight = 88 };
        foreach (var app in apps)
            grid.Children.Add(FolderAppButton(app));

        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(name);
        content.Children.Add(grid);

        var presenter = new Style(typeof(FlyoutPresenter));
        presenter.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 600.0));
        presenter.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12)));
        presenter.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        _openFolder = new Flyout { Content = content, FlyoutPresenterStyle = presenter };
        _openFolderEntry = folder;
        _openFolder.Opened += (_, _) =>
        {
            name.IsTabStop = true;
            (grid.Children.FirstOrDefault() as Control)?.Focus(FocusState.Programmatic);
        };
        _openFolder.Closed += (_, _) => Rename();

        // Centered over the menu, a little above the middle, at its own size.
        int columns = Math.Min(apps.Count, 4), rows = (apps.Count + 3) / 4;
        double width = columns * grid.ItemWidth + 24 + 2, height = 40 + 8 + rows * grid.ItemHeight + 24 + 2;
        _openFolder.ShowAt(root, new FlyoutShowOptions
        {
            Position = new Windows.Foundation.Point(Math.Max(0, (root.ActualWidth - width) / 2), Math.Max(0, (root.ActualHeight - height) / 3)),
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
        });
    }

    private Button FolderAppButton(AppEntry app)
    {
        var stack = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(new Image { Source = app.Icon, Width = 32, Height = 32 });
        stack.Children.Add(new TextBlock
        {
            Text = app.Name,
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            MaxWidth = 84,
        });
        var button = new Button
        {
            Content = stack,
            Width = 92,
            Height = 84,
            Padding = new Thickness(4),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, app.Name);
        ToolTipService.SetToolTip(button, app.Name);
        button.Click += (_, _) =>
        {
            _openFolder?.Hide();
            LaunchApp(app);
        };
        button.ContextRequested += (_, e) =>
        {
            e.Handled = true;
            ShowAppMenu(app, button, e.TryGetPosition(button, out var p) ? p : null, extra: menu =>
            {
                menu.Items.Insert(0, MenuItem("Remove from folder", "", () =>
                {
                    _openFolder?.Hide();
                    State.RemoveFromFolder(app);
                }));
            });
        };
        AttachDrag(button, () => app);
        return button;
    }

    /// <summary>
    /// Lets apps in a pinned list be dropped onto one another to make a folder (or into one).
    /// Works alongside the list's own reordering: the drop target is the item whose middle is
    /// under the pointer, and the grouping happens once the list is done.
    /// </summary>
    public void AttachFolderDrop(ListViewBase list, Func<object?, AppEntry?>? appOf = null)
    {
        appOf ??= item => item as AppEntry;
        AppEntry? dragged = null;
        AppEntry? target = null;
        SelectorItem? highlighted = null;

        void Highlight(SelectorItem? item)
        {
            if (highlighted == item)
                return;
            highlighted?.ClearValue(Control.BackgroundProperty);
            highlighted = item;
            if (item is not null)
                item.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x50, 0x80, 0x80, 0x80));
        }

        list.DragItemsStarting += (_, e) =>
        {
            dragged = e.Items.Count == 1 && appOf(e.Items[0]) is { IsFolder: false } app ? app : null;
            target = null;
        };
        list.AddHandler(UIElement.DragOverEvent, new DragEventHandler((_, e) =>
        {
            if (dragged is null)
                return;
            target = null;
            SelectorItem? over = null;
            var point = e.GetPosition(list);
            for (int i = 0; i < list.Items.Count; i++)
            {
                if (list.ContainerFromIndex(i) is not SelectorItem container || appOf(container.Content) is not { } app || app == dragged)
                    continue;
                var origin = container.TransformToVisual(list).TransformPoint(default);
                double w = container.ActualWidth, h = container.ActualHeight;
                // The middle half: nearer the edges is for reordering.
                if (point.X >= origin.X + w / 4 && point.X < origin.X + w * 3 / 4 &&
                    point.Y >= origin.Y + h / 4 && point.Y < origin.Y + h * 3 / 4)
                {
                    target = app;
                    over = container;
                    break;
                }
            }
            Highlight(over);
            if (target is not null)
            {
                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                e.DragUIOverride.Caption = target.IsFolder ? "Add to " + target.Name : "Create folder";
                e.DragUIOverride.IsCaptionVisible = true;
            }
        }), handledEventsToo: true);
        list.AddHandler(UIElement.DragLeaveEvent, new DragEventHandler((_, _) =>
        {
            Highlight(null);
            target = null; // Or a drop outside (on the desktop) would still make the folder.
        }), handledEventsToo: true);
        list.DragItemsCompleted += (_, e) =>
        {
            Highlight(null);
            if (dragged is { } app && target is { } onto && e.DropResult != Windows.ApplicationModel.DataTransfer.DataPackageOperation.None)
                State.GroupWith(onto.ParsingName, app);
            dragged = target = null;
        };
    }

    /// <summary>The listed apps grouped by heading, "#" first; then the tools, if tidied away.</summary>
    public List<AppGroup> AppGroups()
    {
        var listing = Catalog.Listing;
        var items = listing.Listed.Select(a => (Name: a.Name, Key: a.GroupKey, Item: (object)a))
            .Concat(listing.ListFolders.Select(f => (Name: f.Name, Key: LetterIndex.Current.HeadingOf(f.Name),
                Item: (object)ListFolder(f.Name, f.Apps))));
        var groups = items
            .GroupBy(i => i.Key)
            .OrderBy(g => LetterIndex.Current.OrderOf(g.Key))
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new AppGroup(g.Key, g.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).Select(i => i.Item)))
            .ToList();
        if (listing.Tools.Count > 0)
        {
            // In folders, as the classic menus have them: Administrative Tools, Windows Kits...
            // A folder of one is just that tool.
            var tools = listing.Tools
                .GroupBy(t => TopFolder(listing.TreePath(t) ?? AppListing.ToolsFolder), StringComparer.CurrentCultureIgnoreCase)
                .Select(g => g.Count() == 1
                    ? (Name: g.First().Name, Item: (object)g.First())
                    : (Name: listing.FolderName(g.Key), Item: (object)ListFolder(listing.FolderName(g.Key), g.ToList())))
                .OrderBy(i => i.Item is AppFolderItem ? 0 : 1)
                .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(i => i.Item);
            groups.Add(new AppGroup("⚙", tools, "Tools"));
        }
        return groups;
    }

    private static string TopFolder(string path)
    {
        int slash = path.IndexOf('\\');
        string top = slash < 0 ? path : path[..slash];
        return top.Length == 0 ? AppListing.ToolsFolder : top;
    }

    // Kept while their apps don't change, so they stay open and keep their icon across refreshes.
    private readonly Dictionary<string, AppFolderItem> _listFolders = [];

    private AppFolderItem ListFolder(string name, IReadOnlyList<AppEntry> apps)
    {
        if (_listFolders.TryGetValue(name, out var cached) && cached.Apps.SequenceEqual(apps))
            return cached;
        var folder = new AppFolderItem(name, apps);
        _listFolders[name] = folder;
        _ = LoadListFolderIconAsync(folder);
        return folder;
    }

    private static async Task LoadListFolderIconAsync(AppFolderItem folder)
    {
        try
        {
            string path = FolderIcon.PathFor(folder.Apps);
            if (await FolderIcon.EnsureAsync(folder.Apps, path))
            {
                folder.Icon = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage
                {
                    DecodePixelType = Microsoft.UI.Xaml.Media.Imaging.DecodePixelType.Logical,
                    DecodePixelWidth = 32,
                    DecodePixelHeight = 32,
                    UriSource = new Uri(path),
                };
            }
        }
        catch (Exception ex)
        {
            ErrorLog.Write("List folder icon", ex);
        }
    }

    /// <summary>The apps launched most from this menu, most used first.</summary>
    public List<AppEntry> MostUsed(int count, bool excludePinned)
    {
        var usage = State.State.Usage;
        return Catalog.Apps
            .Where(a => usage.ContainsKey(a.ParsingName) && !(excludePinned && State.IsPinned(a)))
            .OrderByDescending(a => usage[a.ParsingName].Count)
            .ThenByDescending(a => usage[a.ParsingName].LastUtc)
            .Take(count)
            .ToList();
    }

    /// <summary>
    /// The app's jump list (recent files), read on the shell worker. Empty if it has none or
    /// it takes longer than <paramref name="timeoutMs"/>.
    /// </summary>
    public async Task<List<SearchResult>> LoadJumpListAsync(AppEntry app, int max, int timeoutMs = 250)
    {
        if (app.IsFolder)
            return [];
        string appId = app.Record.Aumid ?? app.ParsingName;
        var load = Worker.Run(() => FilesNative.JumpList(appId, max)
            .Select(hit => SearchEngine.ToResult(hit))
            .ToList());
        return await Task.WhenAny(load, Task.Delay(timeoutMs)) == load && load.IsCompletedSuccessfully ? load.Result : [];
    }

    public UserInfo.Result? User { get; private set; }
    public event Action? UserLoaded;

    private async Task LoadUserAsync()
    {
        User = await UserInfo.GetAsync();
        UserLoaded?.Invoke();
    }

    // ---------------------------------------------------------------------------------------------
    // Undo
    // ---------------------------------------------------------------------------------------------

    public sealed record UndoOffer(string Message, Action Run);

    /// <summary>
    /// How to take back the last thing removed from the menu, while the menu offers that: for some
    /// seconds, until the pins change again or the menu closes.
    /// </summary>
    public UndoOffer? Undo { get; private set; }
    public event Action? UndoChanged;
    private bool _undoableChange;

    private void Undoable(string message, Action change, Action undo)
    {
        _undoableChange = true;
        try
        {
            change();
        }
        finally
        {
            _undoableChange = false;
        }
        Undo = new UndoOffer(message, undo);
        UndoChanged?.Invoke();
    }

    /// <summary>Makes a change to the pins that can be taken back.</summary>
    public void UndoablePins(string message, Action change)
    {
        var before = State.CopyPins();
        Undoable(message, change, () => State.RestorePins(before));
    }

    public void RunUndo()
    {
        if (Undo is not { } offer)
            return;
        DropUndo();
        offer.Run();
    }

    public void DropUndo()
    {
        if (Undo is null)
            return;
        Undo = null;
        UndoChanged?.Invoke();
    }

    /// <summary>Unpins apps and folders (with the apps in them).</summary>
    public void Unpin(IReadOnlyList<AppEntry> items)
    {
        string message = items.Count > 1 ? $"{items.Count} items unpinned"
            : items[0].IsFolder ? $"{items[0].Name} and its apps unpinned" : $"{items[0].Name} unpinned";
        UndoablePins(message, () =>
        {
            foreach (var item in items)
                State.Unpin(item);
        });
    }

    // ---------------------------------------------------------------------------------------------
    // Launching
    // ---------------------------------------------------------------------------------------------

    /// <summary>More than this many at once, and the menu asks first: a stray click on "Open" is easy.</summary>
    private const int OpenWithoutAsking = 5;

    /// <summary>Opens several items. False if the answer was no.</summary>
    public async Task<bool> OpenAllAsync(IReadOnlyList<AppEntry> apps, IReadOnlyList<SearchResult> files)
    {
        int count = apps.Count + files.Count;
        if (count > OpenWithoutAsking && !await _window.ConfirmAsync($"Open {count} items?", "They all open at once.", "Open all"))
            return false;
        foreach (var app in apps)
            LaunchApp(app);
        foreach (var file in files)
            Activate(file);
        return true;
    }

    public void LaunchApp(AppEntry app, string? verb = null)
    {
        if (app.IsFolder)
        {
            OpenPinFolder(app);
            return;
        }
        State.RecordLaunch(app);
        Hide();
        AppsNative.Launch(app.ParsingName, verb);
    }

    public void Activate(SearchResult result, bool elevate = false)
    {
        string? verb = elevate ? "runas" : null;
        switch (result.Kind)
        {
            case ResultKind.App when result.App is { } app:
                LaunchApp(app, verb);
                return;
            case ResultKind.Calculator when result.Value is { } value:
                Copy(value);
                Hide();
                return;
            case ResultKind.Command when result.Path is { } command:
                var (file, arguments) = SearchEngine.SplitCommandLine(command);
                Hide();
                FilesNative.Execute(file, arguments, verb, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                return;
        }

        Hide();
        if (result.Uri is { } uri)
            FilesNative.Execute(uri);
        else if (result.Path is { } path)
            FilesNative.Execute(path, verb: verb);
    }

    public void OpenUri(string uri)
    {
        Hide();
        _ = Launcher.LaunchUriAsync(new Uri(uri));
    }

    /// <summary>Puts text on the clipboard. That fails while another program has it open.</summary>
    public static void Copy(string text)
    {
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Clipboard", ex);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Right-click menus
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Handles ContextRequested for any list of apps. Pass the pinned list when it's the
    /// pinned grid, which adds "Move to front".
    /// </summary>
    public void OnAppContextRequested(ContextRequestedEventArgs e, bool inPinned, AppEntry? knownApp = null)
    {
        var app = knownApp ?? e.OriginalSource switch
        {
            SelectorItem { Content: AppEntry a } => a,
            FrameworkElement { DataContext: AppEntry a } => a,
            _ => null,
        };
        if (app is null)
            return;
        e.Handled = true;
        var target = (FrameworkElement)e.OriginalSource;
        Windows.Foundation.Point? point = e.TryGetPosition(target, out var p) ? p : null;
        if (ShowSelectionMenu(target, point))
            return;
        _ = ShowAppMenuAsync(app, inPinned, target, point, extra: menu => AddSelect(menu, target));
    }

    /// <summary>
    /// A right-click on one of several selected items: the menu for all of them. False if the
    /// item under the pointer isn't selected.
    /// </summary>
    public bool ShowSelectionMenu(FrameworkElement target, Windows.Foundation.Point? point)
    {
        if (ItemAround(target) is not { Content: { } item } || !Selection.IsSelected(item))
            return false;
        ShowMenuAt(Selection.Menu(), target, point);
        return true;
    }

    /// <summary>
    /// The list item a right-click was on: the mouse hits something inside it (its icon, its
    /// text), the keyboard gives the item itself.
    /// </summary>
    private static SelectorItem? ItemAround(DependencyObject? element)
    {
        while (element is not (null or SelectorItem))
            element = VisualTreeHelper.GetParent(element);
        return element as SelectorItem;
    }

    /// <summary>"Select", to start picking several items with this one (Ctrl+click's menu twin).</summary>
    public void AddSelect(MenuFlyout menu, FrameworkElement target)
    {
        if (ItemAround(target) is not { Content: { } item } container ||
            ItemsControl.ItemsControlFromItemContainer(container) is not ListViewBase list)
            return;
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Select", "", () => Selection.Begin(list, item)));
    }

    /// <summary>Handles ContextRequested for search results and Recommended items.</summary>
    public void OnResultContextRequested(ContextRequestedEventArgs e, bool inRecommended)
    {
        var result = e.OriginalSource switch
        {
            SelectorItem { Content: SearchResult r } => r,
            FrameworkElement { DataContext: SearchResult r } => r,
            _ => null,
        };
        if (result is null)
            return;
        e.Handled = true;

        var target = (FrameworkElement)e.OriginalSource;
        Windows.Foundation.Point? point = e.TryGetPosition(target, out var p) ? p : null;
        if (ShowSelectionMenu(target, point))
            return;

        if (result.App is { } app)
        {
            _ = ShowAppMenuAsync(app, inPinned: false, target, point, extra: menu =>
            {
                if (inRecommended)
                    AddRemoveFromRecommended(menu, result);
                AddSelect(menu, target);
            });
            return;
        }
        if (result.Path is null || result.Kind is not (ResultKind.File or ResultKind.Folder))
            return;

        ShowFileMenu(result.Path, result.Kind == ResultKind.Folder, target, point, menu =>
        {
            if (inRecommended)
                AddRemoveFromRecommended(menu, result);
            AddSelect(menu, target);
        }, open: () => Activate(result));
    }

    /// <summary>The right-click menu for a file or folder: open, its location, copy path, properties.</summary>
    public void ShowFileMenu(string path, bool isFolder, FrameworkElement target, Windows.Foundation.Point? point,
        Action<MenuFlyout>? extra = null, Action? open = null)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem("Open", "", open ?? (() =>
        {
            Hide();
            FilesNative.Execute(path);
        })));
        menu.Items.Add(MenuItem(isFolder ? "Open folder location" : "Open file location", "", () =>
        {
            Hide();
            AppsNative.ShowInFolder(path);
        }));
        menu.Items.Add(MenuItem("Copy as path", "", () => Copy($"\"{path}\"")));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Properties", "", () =>
        {
            Hide();
            FilesNative.Execute(path, verb: "properties");
        }));
        extra?.Invoke(menu);
        ShowMenuAt(menu, target, point);
    }

    /// <summary>The app's right-click menu, for places that aren't lists (cascading menus).</summary>
    public void ShowAppMenu(AppEntry app, FrameworkElement target, Windows.Foundation.Point? point,
        bool inPinned = false, Action<MenuFlyout>? extra = null) =>
        _ = ShowAppMenuAsync(app, inPinned, target, point, extra);

    /// <summary>
    /// Gives a button for a folder (a "place" like Documents) the folder's right-click menu, and
    /// lets it be dragged out like the folder itself.
    /// </summary>
    public void AttachFolder(UIElement element, string? path)
    {
        if (string.IsNullOrEmpty(path))
            return;
        element.ContextRequested += (sender, e) =>
        {
            e.Handled = true;
            var target = (FrameworkElement)sender;
            Windows.Foundation.Point? point = e.TryGetPosition(target, out var p) ? p : null;
            ShowFileMenu(path, isFolder: true, target, point, open: () => OpenShellLocation(path));
        };
        AttachDrag(element, () => path);
    }

    private void AddRemoveFromRecommended(MenuFlyout menu, SearchResult result)
    {
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Remove from list", "", AfterMenu(() =>
            Undoable($"{result.Title} removed from the list", () => Recommended.Hide(result), () => Recommended.Unhide(result)))));
    }

    public static void ShowMenuAt(MenuFlyout menu, FrameworkElement target, Windows.Foundation.Point? point)
    {
        s_openMenu = menu;
        s_focusedRow = FocusManager.GetFocusedElement(target.XamlRoot) is SelectorItem { FocusState: var state } row &&
            ItemsControl.ItemsControlFromItemContainer(row) is ListViewBase list
                ? new FocusedRow(list, row.Content, list.IndexFromContainer(row), state) : null;
        if (point is { } p)
            menu.ShowAt(target, new FlyoutShowOptions { Position = p });
        else
            menu.ShowAt(target);
    }

    /// <summary>
    /// The app's menu, with its jump list's recent files on top. The jump list is read on the
    /// shell worker; if that takes too long the menu opens without it.
    /// </summary>
    private async Task ShowAppMenuAsync(AppEntry app, bool inPinned, FrameworkElement target,
        Windows.Foundation.Point? point, Action<MenuFlyout>? extra = null)
    {
        List<SearchResult> recent = S.Behavior.JumpListsInContextMenu ? await LoadJumpListAsync(app, 6) : [];
        if (!IsShown)
            return;

        var menu = BuildAppMenu(app, inPinned, recent);
        extra?.Invoke(menu);
        ShowMenuAt(menu, target, point);
    }

    private MenuFlyout BuildAppMenu(AppEntry app, bool inPinned, List<SearchResult> recent)
    {
        var menu = new MenuFlyout();
        if (app.IsFolder)
        {
            menu.Items.Add(MenuItem("Open", "", () => OpenPinFolder(app)));
            menu.Items.Add(MenuItem("Ungroup", "", AfterMenu(() => State.Ungroup(app.ParsingName))));
            if (Pinned.IndexOf(app) > 0)
                menu.Items.Add(MenuItem("Move to front", "", AfterMenu(() => State.MovePin(app, 0))));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("Unpin folder and its apps", "", AfterMenu(() => Unpin(new[] { app }))));
            return menu;
        }

        if (recent.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutItem { Text = "Recent", IsEnabled = false });
            foreach (var item in recent)
            {
                var entry = new MenuFlyoutItem { Text = item.Title };
                ToolTipService.SetToolTip(entry, item.Path);
                entry.Icon = item.Icon is { } icon
                    ? new ImageIcon { Source = icon }
                    : new FontIcon { Glyph = item.Glyph };
                entry.Click += (_, _) => Activate(item);
                menu.Items.Add(entry);
            }
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        if (State.IsPinned(app))
        {
            menu.Items.Add(MenuItem("Unpin from Start", "", AfterMenu(() => Unpin(new[] { app }))));
            if (inPinned && Pinned.IndexOf(app) > 0)
                menu.Items.Add(MenuItem("Move to front", "", AfterMenu(() => State.MovePin(app, 0))));
        }
        else
        {
            menu.Items.Add(MenuItem("Pin to Start", "", () => State.Pin(app)));
        }

        // One app per folder: the folder's other shortcuts (and with tidying, its readmes and such).
        if (Catalog.Listing.MoreFrom(app) is { } more)
        {
            var sub = new MenuFlyoutSubItem { Text = "More from " + more.Folder, Icon = new FontIcon { Glyph = "" } };
            bool extras = false;
            foreach (var other in more.Others)
            {
                bool extra = Catalog.Listing.KindOf(other) == AppKind.Extra;
                if (extra && !extras && sub.Items.Count > 0)
                    sub.Items.Add(new MenuFlyoutSeparator());
                extras |= extra;
                var item = new MenuFlyoutItem { Text = other.Name };
                if (other.Icon is { } icon)
                    item.Icon = new ImageIcon { Source = icon };
                item.Click += (_, _) => LaunchApp(other);
                sub.Items.Add(item);
            }
            menu.Items.Add(sub);
        }

        // Keyboard and mouse alike can make folders: "drag onto" has a menu twin.
        if (inPinned && State.FolderOf(app) is null && Pinned.Count > 1)
        {
            var group = new MenuFlyoutSubItem { Text = "Group in a folder with", Icon = new FontIcon { Glyph = "" } };
            foreach (var other in Pinned.Where(p => p != app))
            {
                var item = new MenuFlyoutItem { Text = other.IsFolder ? other.Name + " (folder)" : other.Name };
                var join = AfterMenu(() => State.GroupWith(other.ParsingName, app));
                item.Click += (_, _) => join();
                group.Items.Add(item);
            }
            menu.Items.Add(group);
        }

        if (app.HasFileTarget)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem("Run as administrator", "", () => LaunchApp(app, "runas")));
            menu.Items.Add(MenuItem("Open file location", "", () =>
            {
                Hide();
                AppsNative.ShowInFolder(app.Record.TargetPath!);
            }));
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Uninstall", "", () => OpenUri("ms-settings:appsfeatures")));
        menu.Items.Insert(menu.Items.Count - 1, MenuItem("Hide from Start", "", AfterMenu(() => HideApps(new[] { app }))));
        return menu;
    }

    /// <summary>
    /// Hides apps from every part of the menu (pins stay, for when they're unhidden in Settings).
    /// Saved in settings, which the catalog follows.
    /// </summary>
    public void HideApps(IEnumerable<AppEntry> apps)
    {
        var hide = apps.Where(a => !a.IsFolder && !S.HiddenApps.Contains(a.ParsingName, StringComparer.OrdinalIgnoreCase)).ToList();
        if (hide.Count == 0)
            return;
        var names = hide.Select(a => a.ParsingName).ToList();
        Undoable(hide.Count == 1 ? $"{hide[0].Name} hidden" : $"{hide.Count} apps hidden", () => Settings.Update(s =>
        {
            foreach (string name in names)
                if (!s.HiddenApps.Contains(name, StringComparer.OrdinalIgnoreCase))
                    s.HiddenApps.Add(name);
        }), () => Settings.Update(s => s.HiddenApps.RemoveAll(h => names.Contains(h, StringComparer.OrdinalIgnoreCase))));
    }

    /// <summary>Recent files as menu entries (for a CascadeMenu), with their menus and drag.</summary>
    public List<CascadeItem> RecentItems()
    {
        var items = new List<CascadeItem>();
        var recent = Recommended.Items;
        if (recent.Count == 0 && S.Recommended.RecentFiles && Recommended.WindowsTrackingOff)
        {
            items.Add(new CascadeItem { Text = "Windows isn't keeping a list of recent files" });
            items.Add(new CascadeItem
            {
                Text = "Turn it on in Settings",
                Glyph = "",
                Invoke = () => OpenUri("ms-settings:personalization-start"),
            });
            return items;
        }
        if (recent.Count == 0)
            items.Add(new CascadeItem { Text = "No recent files" });
        foreach (var result in recent.Take(15))
        {
            items.Add(new CascadeItem
            {
                Text = result.Title,
                Image = result.Icon,
                Glyph = string.IsNullOrEmpty(result.Glyph) ? null : result.Glyph,
                Invoke = () => Activate(result),
                DragItem = result,
                ContextMenu = (target, point) =>
                {
                    if (result.App is { } app)
                        ShowAppMenu(app, target, point);
                    else if (result.Path is { } path)
                        ShowFileMenu(path, result.Kind == ResultKind.Folder, target, point, open: () => Activate(result));
                },
            });
        }
        return items;
    }

    public static MenuFlyoutItem MenuItem(string text, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>The list item that had the focus when a right-click menu opened.</summary>
    private sealed record FocusedRow(ListViewBase List, object Item, int Index, FocusState State)
    {
        /// <summary>
        /// Focuses the item again, or if it's gone the one now in its place. (XAML would go to the
        /// next control after the list, or the window's first one.)
        /// </summary>
        public void Restore()
        {
            int at = List.Items.IndexOf(Item);
            at = at >= 0 ? at : Math.Min(Index, List.Items.Count - 1);
            if (at < 0 || List.XamlRoot is null)
                return;
            List.ScrollIntoView(List.Items[at]);
            List.UpdateLayout(); // A new or scrolled away item has no container to focus before this.
            (List.ContainerFromIndex(at) as Control)?.Focus(State);
        }
    }

    private static MenuFlyout? s_openMenu;
    private static FocusedRow? s_focusedRow;

    /// <summary>
    /// For menu items that take things out of the list the menu is for: does it once the menu has
    /// closed, and then puts the focus on the item that took the place of the one removed.
    /// </summary>
    public static Action AfterMenu(Action action) => () =>
    {
        var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (s_openMenu is not { IsOpen: true } menu)
        {
            queue.TryEnqueue(() => action()); // A button's own menu.
            return;
        }
        var row = s_focusedRow;
        menu.Closed += (_, _) => queue.TryEnqueue(() => // (Once the closing menu has given the focus back.)
        {
            action();
            row?.Restore();
        });
    };

    // ---------------------------------------------------------------------------------------------
    // Account and power
    // ---------------------------------------------------------------------------------------------

    /// <summary>The account menu: settings, lock, sign out.</summary>
    public MenuFlyout UserMenu(FlyoutPlacementMode placement = FlyoutPlacementMode.Top)
    {
        var menu = new MenuFlyout { Placement = placement };
        menu.Items.Add(MenuItem("Change account settings", "", () => OpenUri("ms-settings:accounts")));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Lock", "", () => { Hide(); Power.Lock(); }));
        menu.Items.Add(MenuItem("Sign out", "", () => { Hide(); Power.SignOut(); }));
        return menu;
    }

    /// <summary>The power menu, with this menu's settings and exit at the bottom.</summary>
    public MenuFlyout PowerMenu(FlyoutPlacementMode placement = FlyoutPlacementMode.Top)
    {
        var menu = new MenuFlyout { Placement = placement };
        if (Power.CanSleep)
            menu.Items.Add(MenuItem("Sleep", "", () => { Hide(); Power.Sleep(); }));
        menu.Items.Add(MenuItem("Shut down", "", () => { Hide(); Power.ShutDown(); }));
        menu.Items.Add(MenuItem("Restart", "", () => { Hide(); Power.Restart(); }));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Start menu settings", "", OpenStartSettings));
        menu.Items.Add(MenuItem("Exit Doorstep", "", () => App.Current.Quit()));
        return menu;
    }

    public void OpenStartSettings()
    {
        App.Current.OpenSettings(); // First, while we still hold the foreground to hand on.
        Hide();
    }

    // ---------------------------------------------------------------------------------------------
    // Folders
    // ---------------------------------------------------------------------------------------------

    private static readonly Dictionary<FooterFolder, (string Name, string Glyph)> FolderInfo = new()
    {
        [FooterFolder.Settings] = ("Settings", ""),
        [FooterFolder.FileExplorer] = ("File Explorer", ""),
        [FooterFolder.Documents] = ("Documents", ""),
        [FooterFolder.Downloads] = ("Downloads", ""),
        [FooterFolder.Music] = ("Music", ""),
        [FooterFolder.Pictures] = ("Pictures", ""),
        [FooterFolder.Videos] = ("Videos", ""),
        [FooterFolder.Network] = ("Network", ""),
        [FooterFolder.PersonalFolder] = ("Personal folder", ""),
    };

    public static string FolderDisplayName(FooterFolder folder) => FolderInfo[folder].Name;
    public static string FolderGlyph(FooterFolder folder) => FolderInfo[folder].Glyph;

    /// <summary>Opens a shell location (a path, shell: name or ::{CLSID}) in File Explorer.</summary>
    public void OpenShellLocation(string location)
    {
        Hide();
        // Explorer splits its command line at commas, so a path goes in quotes.
        string argument = Path.IsPathFullyQualified(location) ? $"\"{location}\"" : location;
        Process.Start(new ProcessStartInfo("explorer.exe", argument) { UseShellExecute = false })?.Dispose();
    }

    public void RunProgram(string file, string? arguments = null)
    {
        Hide();
        FilesNative.Execute(file, arguments, null, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    /// <summary>The folder on disk behind a footer/places folder; null for ones that aren't folders.</summary>
    public static string? FolderPath(FooterFolder folder) => folder switch
    {
        FooterFolder.Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        FooterFolder.Downloads => DownloadsPath(),
        FooterFolder.Music => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        FooterFolder.Pictures => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        FooterFolder.Videos => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        FooterFolder.PersonalFolder => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        _ => null,
    };

    // .NET has no SpecialFolder for Downloads; Explorer keeps it here (it can be moved).
    private static string DownloadsPath()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders");
        return key?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") as string
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    // ---------------------------------------------------------------------------------------------
    // Dragging out (to the desktop, the taskbar, a folder or another app)
    // ---------------------------------------------------------------------------------------------

    /// <summary>Lets a list's items be dragged out. Pinned lists also reorder, which needs Move.</summary>
    public void AttachDrag(ListViewBase list, bool reorders = false)
    {
        list.CanDragItems = true;
        list.DragItemsStarting += (_, e) =>
        {
            // (Dragging one of several selected items, Items has all of them.)
            if (!FillDrag(e.Data, e.Items, reorders) && !reorders)
                e.Cancel = true; // Nothing to drop anywhere: a settings page, a web search.
            else
                DraggedItem = e.Items.FirstOrDefault();
        };
        list.DragItemsCompleted += (_, _) => DraggedItem = null;
    }

    public void AttachDrag(UIElement element, Func<object?> item)
    {
        element.CanDrag = true;
        element.DragStarting += (_, e) =>
        {
            if (item() is not { } value || !FillDrag(e.Data, new object[] { value }, reorders: false))
                e.Cancel = true;
            else
                DraggedItem = value;
        };
        element.DropCompleted += (_, _) => DraggedItem = null;
    }

    /// <summary>What's being dragged out of one of our lists right now, for drops inside the menu.</summary>
    public object? DraggedItem { get; private set; }

    /// <summary>
    /// Puts the items on the drag as files: apps as shortcuts (made on the spot, like Windows'
    /// own Start menu does), files and folders as themselves. False if there's nothing to drag.
    /// </summary>
    private bool FillDrag(Windows.ApplicationModel.DataTransfer.DataPackage data, IEnumerable<object> items, bool reorders)
    {
        var storage = new List<Windows.Storage.IStorageItem>();
        foreach (var item in items)
        {
            try
            {
                string? path = item switch
                {
                    AppEntry { IsFolder: false } app => ShortcutFor(app),
                    SearchResult { App: { } app } => ShortcutFor(app),
                    SearchResult { Kind: ResultKind.File or ResultKind.Folder, Path: { } p } => p,
                    ProgramRow { App: { } app } => ShortcutFor(app),
                    Tile { App: { IsFolder: false } app } => ShortcutFor(app), // (A tile folder is only ours.)
                    ProgramRow { Folder: { } folder } => ProgramsTree.FolderPath(folder.RelativePath),
                    string p => p,
                    _ => null,
                };
                if (path is null)
                    continue;
                // Quick for local paths, and the drag has to have its data before it starts.
                if (Directory.Exists(path))
                    storage.Add(Windows.Storage.StorageFolder.GetFolderFromPathAsync(path).AsTask().GetAwaiter().GetResult());
                else if (File.Exists(path))
                    storage.Add(Windows.Storage.StorageFile.GetFileFromPathAsync(path).AsTask().GetAwaiter().GetResult());
            }
            catch (Exception ex)
            {
                ErrorLog.Write("Drag", ex);
            }
        }
        if (storage.Count == 0)
            return false;
        data.SetStorageItems(storage);
        // Copy or link only: a recent file dragged to the desktop must not be moved there. Pinned
        // lists hold only apps (shortcuts we made), and their reordering needs Move.
        data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy |
            Windows.ApplicationModel.DataTransfer.DataPackageOperation.Link |
            (reorders ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move : 0);
        // Explorer moves a file dragged within one drive unless told otherwise; for the shortcuts
        // we make, that takes them out of our folder. Ask it to copy: a copied shortcut is a
        // shortcut on the desktop, which is what Windows' own Start menu leaves there.
        var effect = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using (var writer = new Windows.Storage.Streams.DataWriter(effect.GetOutputStreamAt(0)))
        {
            writer.ByteOrder = Windows.Storage.Streams.ByteOrder.LittleEndian;
            writer.WriteUInt32(1); // DROPEFFECT_COPY
            writer.StoreAsync().AsTask().GetAwaiter().GetResult();
            writer.DetachStream();
        }
        data.SetData("Preferred DropEffect", effect);
        return true;
    }

    /// <summary>
    /// A shortcut to the app, named after it, in our data folder. A desktop app's own Start menu
    /// shortcut is copied, as Windows' Start menu drags that one: it has the real target, icon and
    /// app ID. A shortcut to the app's entry in the apps list only works for Store apps; the taskbar
    /// shows no icon for some desktop apps pinned that way (Edge, Office).
    /// </summary>
    private static string ShortcutFor(AppEntry app)
    {
        string dir = Path.Combine(AppPaths.DataDir, "Shortcuts");
        Directory.CreateDirectory(dir);
        string name = string.Concat(app.Name.Split(Path.GetInvalidFileNameChars())).Trim();
        string path = Path.Combine(dir, (name.Length > 0 ? name : "App") + ".lnk");
        if (!app.IsPackaged && StartMenuShortcut(name) is { } original)
        {
            // Copied each time, as the original changes when the app updates.
            File.Copy(original, path, overwrite: true);
            return path;
        }
        if (!File.Exists(path))
            AppsNative.CreateShortcut(app.ParsingName, path);
        return path;
    }

    /// <summary>The app's shortcut in this user's or all users' Start Menu\Programs, if it has one.</summary>
    private static string? StartMenuShortcut(string name)
    {
        if (name.Length == 0)
            return null;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            string root = Environment.GetFolderPath(folder);
            if (root.Length > 0 && Directory.Exists(root) &&
                Directory.EnumerateFiles(root, name + ".lnk", options).FirstOrDefault() is { } found)
                return found;
        }
        return null;
    }

    public void OpenFolder(FooterFolder folder)
    {
        Hide();
        switch (folder)
        {
            case FooterFolder.Settings:
                _ = Launcher.LaunchUriAsync(new Uri("ms-settings:"));
                return;
            case FooterFolder.FileExplorer:
                AppsNative.Launch("Microsoft.Windows.Explorer");
                return;
        }
        string shellPath = folder switch
        {
            FooterFolder.Documents => "shell:Personal",
            FooterFolder.Downloads => "shell:Downloads",
            FooterFolder.Music => "shell:My Music",
            FooterFolder.Pictures => "shell:My Pictures",
            FooterFolder.Videos => "shell:My Video",
            FooterFolder.Network => "shell:NetworkPlacesFolder",
            _ => "shell:Profile",
        };
        Process.Start(new ProcessStartInfo("explorer.exe", shellPath) { UseShellExecute = false })?.Dispose();
    }
}
