using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using Doorstep.Apps;
using Doorstep.Search;
using Doorstep.Settings;
using Doorstep.Storage;

namespace Doorstep.Layouts;

/// <summary>Inspired by the Windows 10 Start menu, in Windows 11 materials.</summary>
public sealed partial class Windows10Layout : UserControl, IStartLayout
{
    private const int MostUsedCount = 4;
    private static readonly string[] TileSizes = ["Small", "Medium", "Wide", "Large"];

    private readonly MenuContext _context;
    private readonly SearchController _search;
    private readonly ObservableCollection<Tile> _tiles = [];
    private readonly List<TextBlock> _railLabels = [];
    private PersonPicture? _railPicture;
    private TextBlock? _railUserName;
    private bool _railOpen;

    internal Windows10Layout(MenuContext context)
    {
        _context = context;
        InitializeComponent();

        TileGrid.ItemsSource = _tiles;
        context.Pinned.CollectionChanged += OnPinnedChanged;
        context.State.PinsChanged += RebuildTiles; // Tile sizes change without the pins changing.
        context.UserLoaded += ShowUser;
        context.AppsChanged += OnAppsChanged;

        AllApps.Attach(context);
        AllApps.ItemFontSize = 12;
        _search = new SearchController(context, SearchBoxElement, SearchView);
        _search.ActiveChanged += _ => UpdatePanes();
        SearchBoxElement.SizeChanged += (_, e) =>
        {
            // The results start below the box, which grows with Windows' text size.
            SearchView.Margin = new Thickness(4, e.NewSize.Height + 24, 12, 0);
            // In a narrow list the whole hint would run under the magnifier.
            SearchBoxElement.PlaceholderText = e.NewSize.Width < 48 + 125 * context.TextScale ? "Search" : "Type here to search";
        };

        // Tiles drag out like any app; dropped on the board they go where they're dropped
        // (OnBoardDrop), and apps dragged in from the lists are pinned there.
        context.AttachDrag(TileGrid, reorders: true);
        context.Selection.LayoutActions = SelectedTileActions;
        context.AttachDrag(MostUsedList);
        TilesScroll.SizeChanged += OnTilesScrollSizeChanged;
        TileGrid.Loaded += (_, _) => RebuildTiles();
        // Tiles jump straight to their spots: the list's own add/move animations slide them in
        // from elsewhere every time the board is redrawn.
        TileGrid.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection();
        ActualThemeChanged += (_, _) => RebuildTiles();
        SizeChanged += (_, _) => FitAppsColumn();
        // Pressing anywhere else closes the opened-out rail; the press still does its own thing.
        AddHandler(PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (_railOpen && e.GetCurrentPoint(Rail).Position.X > Rail.ActualWidth)
                SetRailOpen(false);
        }), handledEventsToo: true);

        BuildRail();
        AddAppsResizeGrip();
        ApplySettings();
        ShowUser();
        RebuildTiles();
    }

    public FrameworkElement View => this;
    public TextBox SearchBox => SearchBoxElement;

    public void Detach()
    {
        _context.Pinned.CollectionChanged -= OnPinnedChanged;
        _context.State.PinsChanged -= RebuildTiles;
        _context.UserLoaded -= ShowUser;
        _context.AppsChanged -= OnAppsChanged;
        AllApps.Detach();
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
        SetRailOpen(false);
        if (_openFolder is not null)
        {
            _openFolder = null;
            RebuildTiles();
        }
        AllApps.Reset();
        UpdatePanes();
        TilesScroll.ChangeView(0, 0, null, disableAnimation: true);
    }

    public bool HandleEscape()
    {
        if (_openFolder is not null)
        {
            _openFolder = null;
            RebuildTiles();
            return true;
        }
        if (!_railOpen)
            return false;
        SetRailOpen(false);
        return true;
    }

    public void ApplySettings()
    {
        MenuTint.Visibility = _context.S.Layout.AccentTint ? Visibility.Visible : Visibility.Collapsed;
        FitAppsColumn();
        RebuildTiles();
        RefreshMostUsed();
        _search.Refresh();
    }

    public void SetStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdatePanes()
    {
        bool searching = _search.IsActive;
        SearchView.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        TilesPane.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        MostUsedPanel.Visibility = !searching && _context.S.Layout.MostUsed10 && MostUsedList.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AllApps.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnAppsChanged()
    {
        RefreshMostUsed();
        _search.Refresh();
    }

    private void RefreshMostUsed()
    {
        var used = _context.S.Layout.MostUsed10 ? _context.MostUsed(MostUsedCount, excludePinned: false) : [];
        if (MostUsedList.ItemsSource is not List<AppEntry> current || !current.SequenceEqual(used))
            MostUsedList.ItemsSource = used;
        UpdatePanes();
    }

    private void OnAppClick(object sender, ItemClickEventArgs e)
    {
        if (_context.Selection.HandleClick(sender, e))
            return;
        if (e.ClickedItem is AppEntry app)
            _context.LaunchApp(app);
    }

    private void OnAppContextRequested(UIElement sender, ContextRequestedEventArgs e) =>
        _context.OnAppContextRequested(e, inPinned: false);

    // ---------------------------------------------------------------------------------------------
    // The app list's width: drag its right edge
    // ---------------------------------------------------------------------------------------------

    private bool _draggingAppsEdge;
    private double _dragStartX, _dragStartWidth;

    /// <summary>The app list at the width set for it, or less where the menu is too narrow for that and tiles.</summary>
    private void FitAppsColumn()
    {
        if (!_draggingAppsEdge)
            AppsColumn.Width = new GridLength(FitAppsWidth(_context.S.Layout.AppList10Width));
    }

    private double FitAppsWidth(double width)
    {
        if (ActualWidth == 0)
            return width; // Not laid out yet.
        double max = Math.Min(LayoutSettings.MaxAppList10Width, ActualWidth - 52 - 200); // Leave the tiles some room.
        return Math.Round(Math.Clamp(width, LayoutSettings.MinAppList10Width, Math.Max(LayoutSettings.MinAppList10Width, max)));
    }

    private void AddAppsResizeGrip()
    {
        var grip = new Controls.CursorGrip(Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast)
        {
            Width = 8,
            Margin = new Thickness(0, 0, -4, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        Grid.SetColumn(grip, 1);
        Canvas.SetZIndex(grip, 10);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, "Resize app list");
        ColumnsGrid.Children.Add(grip);

        grip.PointerPressed += (_, e) =>
        {
            _draggingAppsEdge = grip.CapturePointer(e.Pointer);
            _dragStartX = e.GetCurrentPoint(this).Position.X;
            _dragStartWidth = AppsColumn.Width.Value;
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (!_draggingAppsEdge)
                return;
            double width = _dragStartWidth + e.GetCurrentPoint(this).Position.X - _dragStartX;
            AppsColumn.Width = new GridLength(FitAppsWidth(width));
            e.Handled = true;
        };
        void Finish()
        {
            if (!_draggingAppsEdge)
                return;
            _draggingAppsEdge = false;
            double width = AppsColumn.Width.Value;
            if (width != _dragStartWidth) // Only pressed: keep the set width, which may be more than fits now.
                _context.Settings.Update(x => x.Layout.AppList10Width = width);
        }
        grip.PointerReleased += (_, e) => { grip.ReleasePointerCapture(e.Pointer); Finish(); e.Handled = true; };
        grip.PointerCaptureLost += (_, _) => Finish();
    }

    // ---------------------------------------------------------------------------------------------
    // Tiles: groups on a board, each tile where it was put (TileBoard has the rules)
    // ---------------------------------------------------------------------------------------------

    private const double HeaderHeight = 40, GroupSpacing = 8, BandHeader = 44;

    /// <summary>
    /// The space between group columns: the usual 28, closed up to as little as MinGroupGap when
    /// that makes room for one more column (on a menu as wide as the screen, say).
    /// </summary>
    private double _groupGap = DefaultGroupGap;
    private const double DefaultGroupGap = 28, MinGroupGap = 8;
    /// <summary>How far an open folder's band reaches past its group's tiles on each side.</summary>
    private const double BandPad = 14;

    /// <summary>Where a group landed on the board, for finding what's under a drag.</summary>
    private sealed record GroupBox(TileGroup Group, int Index, double X, double Y, double TilesTop, double Height,
        string? FolderId, int FolderBottom, double BandTop, double BandHeight, double Shift);

    /// <summary>What a drop would do: place the tile, put it in a folder, or move a group.</summary>
    private sealed record DropTarget(string Kind, int Group, int Col, int Row, string? Pin, Windows.Foundation.Rect Marker, string Caption);

    private readonly List<GroupBox> _boxes = [];
    private double[] _columnBottoms = [];
    private string? _openFolder;
    private Button? _folderLabel;
    private TileGroup? _draggedGroup;
    private Microsoft.UI.Xaml.Shapes.Rectangle? _marker;
    private bool _rendering;
    private int _boardColumns;

    private int GroupWidth => _context.S.Layout.MoreTiles ? 8 : 6;

    private (int W, int H) SizeOf(string id) => TileBoard.SizeOf(_context.State.TileSize(id));

    private void OnPinnedChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs? e) =>
        RebuildTiles();

    private void OnTilesScrollSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Board.MinHeight = Math.Floor(e.NewSize.Height); // Tiles can be dropped anywhere below the last ones.
        var (columns, gap) = BoardColumns();
        if (columns != _boardColumns || gap != _groupGap)
            RebuildTiles();
    }

    private (int Columns, double Gap) BoardColumns()
    {
        double groupPx = GroupWidth * Tile.Cell;
        double room = TilesScroll.ActualWidth - BandPad - 12; // The board's space at the sides (Render).
        int columns = Math.Max(1, (int)((room + MinGroupGap) / (groupPx + MinGroupGap)));
        if (columns == 1)
            return (1, DefaultGroupGap);
        double gap = Math.Clamp(Math.Floor((room - columns * groupPx) / (columns - 1)), MinGroupGap, DefaultGroupGap);
        return (columns, gap);
    }

    private void RebuildTiles()
    {
        if (_rendering)
            return;
        _rendering = true;
        try
        {
            Render();
        }
        finally
        {
            _rendering = false;
        }
    }

    private void Render()
    {
        var state = _context.State;
        var groups = state.State.TileGroups;
        int width = GroupWidth;
        if (TileBoard.Sync(groups, state.State.Pins ?? [], SizeOf, width))
            state.SaveSoon();

        var byId = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in _context.Pinned)
            byId.TryAdd(app.ParsingName, app);
        // By the saved pins: the pinned list can be part-way through an update, without the folder.
        if (_openFolder is not null && state.Folder(_openFolder) is null)
            _openFolder = null;
        // A group with only apps that aren't installed right now (or hidden) waits for them unseen.
        var shown = Enumerable.Range(0, groups.Count).Where(i => groups[i].Tiles.Any(t => byId.ContainsKey(t.Id))).ToList();

        bool accent = _context.S.Layout.AccentTint;
        double groupPx = width * Tile.Cell;
        (_boardColumns, _groupGap) = BoardColumns();
        var bottoms = new double[_boardColumns];
        var tiles = new List<Tile>();
        _boxes.Clear();
        BackLayer.Children.Clear();
        FrontLayer.Children.Clear();
        _marker = null;

        for (int n = 0; n < shown.Count; n++)
        {
            int index = shown[n];
            var group = groups[index];
            int column = Array.IndexOf(bottoms, bottoms.Min()); // Each group goes where there's most room.
            double x = column * (groupPx + _groupGap), y = bottoms[column];
            double tilesTop = y + HeaderHeight;
            double bottom = tilesTop + TileBoard.Rows(group, SizeOf) * Tile.Cell;

            // An open folder: its apps in a band under the folder's row, and the tiles below
            // it moved down to make room, as Windows 10 did.
            string? folderId = null;
            int folderBottom = int.MaxValue;
            double bandTop = 0, bandHeight = 0, shift = 0;
            List<Tile> above = [], band = [], below = [];
            var folderPlace = _openFolder is null ? null
                : group.Tiles.FirstOrDefault(p => string.Equals(p.Id, _openFolder, StringComparison.OrdinalIgnoreCase));
            if (folderPlace is not null && byId.TryGetValue(folderPlace.Id, out var folder) && folder.FolderApps is { } apps)
            {
                folderId = folder.ParsingName;
                folderBottom = folderPlace.Row + SizeOf(folderPlace.Id).H;
                int bandRow = group.Tiles.Where(p => p.Row < folderBottom).Max(p => p.Row + SizeOf(p.Id).H);
                var inside = new TileGroup();
                var bandTiles = new List<(Tile Tile, TilePlace Place)>();
                foreach (var app in apps)
                {
                    var (w, h) = SizeOf(app.ParsingName);
                    var (col, row) = TileBoard.FirstFree(inside, w, h, width, SizeOf);
                    var place = new TilePlace { Id = app.ParsingName, Col = col, Row = row };
                    inside.Tiles.Add(place);
                    bandTiles.Add((new Tile(app, state.TileSize(app), accent, folderId), place));
                }
                bandTop = tilesTop + bandRow * Tile.Cell + 6;
                bandHeight = BandHeader + TileBoard.Rows(inside, SizeOf) * Tile.Cell + 8;
                shift = (bandRow - folderBottom) * Tile.Cell + bandHeight + 12;
                foreach (var (tile, place) in bandTiles)
                {
                    tile.X = x + place.Col * Tile.Cell;
                    tile.Y = bandTop + BandHeader + place.Row * Tile.Cell;
                    band.Add(tile);
                }
                AddBand(folder, x, groupPx, bandTop, bandHeight,
                    x + (folderPlace.Col + SizeOf(folderPlace.Id).W / 2.0) * Tile.Cell);
                bottom = Math.Max(bottom + (group.Tiles.Any(p => p.Row >= folderBottom) ? shift : 0), bandTop + bandHeight);
            }

            // In the order they're seen, for the keyboard and screen readers: an open folder's
            // apps come between the tiles above and below them.
            foreach (var place in group.Tiles.OrderBy(t => t.Row).ThenBy(t => t.Col))
            {
                if (!byId.TryGetValue(place.Id, out var app))
                    continue; // Pinned, but not installed right now.
                (place.Row >= folderBottom ? below : above).Add(new Tile(app, state.TileSize(app), accent)
                {
                    X = x + place.Col * Tile.Cell,
                    Y = tilesTop + place.Row * Tile.Cell + (place.Row >= folderBottom ? shift : 0),
                });
            }
            tiles.AddRange(above.Concat(band).Concat(below));

            _boxes.Add(new GroupBox(group, index, x, y, tilesTop, bottom - y, folderId, folderBottom, bandTop, bandHeight, shift));
            AddHeader(group, n + 1, n > 0 ? shown[n - 1] : null, n < shown.Count - 1 ? shown[n + 1] : null, x, y, groupPx);
            bottoms[column] = bottom + GroupSpacing;
        }
        _columnBottoms = bottoms;

        // Same tiles in the same spots: keep the items (and focus) as they are.
        // (A folder that changed is a new entry, though its name and place are the same.)
        (AppEntry, string) Key(Tile t) => (t.App, $"{t.Size}|{t.X},{t.Y}|{t.Theme}|{t.InFolder}");
        if (!tiles.Select(Key).SequenceEqual(_tiles.Select(Key)))
        {
            _tiles.Clear();
            foreach (var tile in tiles)
                _tiles.Add(tile);
        }

        double boardWidth = Math.Max(groupPx, _boardColumns * (groupPx + _groupGap) - _groupGap);
        double boardHeight = bottoms.Max() + 2 * Tile.Cell; // Room below to start a new group.
        // Room on the left for an open folder's band, which reaches past its group.
        Board.Padding = new Thickness(BandPad, 0, 0, 0);
        Board.Width = boardWidth + BandPad + 12;
        Board.Height = boardHeight;
        TileGrid.Width = boardWidth;
        TileGrid.Height = boardHeight;
        TilesEmptyText.Visibility = _tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _context.UseIconSize(_tiles.Select(t => t.IconSize).Append(32).Max());
    }

    private Windows.UI.Color Wash(byte alpha) => ActualTheme == ElementTheme.Light
        ? Windows.UI.Color.FromArgb((byte)(alpha * 2 / 3), 0, 0, 0)
        : Windows.UI.Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF);

    private static Windows.UI.Color Accent(byte alpha)
    {
        var color = new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
        color.A = alpha;
        return color;
    }

    /// <summary>
    /// A group's name above its tiles (click to name it) and its handle. The groups shown before
    /// and after it are given by their place among all the groups.
    /// </summary>
    private void AddHeader(TileGroup group, int number, int? previous, int? next, double x, double y, double width)
    {
        var name = new TextBox
        {
            Text = group.Name,
            Width = width - 40,
            Padding = new Thickness(6, 6, 6, 4),
            BorderThickness = new Thickness(0),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            IsSpellCheckEnabled = false,
        };
        AutomationProperties.SetName(name, "Group name");
        // "Name group" only on hover or while typing, as Windows 10 did.
        name.PointerEntered += (_, _) => name.PlaceholderText = "Name group";
        name.PointerExited += (_, _) => { if (name.FocusState == FocusState.Unfocused) name.PlaceholderText = ""; };
        name.GotFocus += (_, _) => name.PlaceholderText = "Name group";
        name.LostFocus += (_, _) =>
        {
            name.PlaceholderText = "";
            string text = name.Text.Trim();
            if (text != group.Name)
            {
                group.Name = text;
                DispatcherQueue.TryEnqueue(_context.State.TilesChanged);
            }
        };
        name.KeyDown += (_, e) =>
        {
            if (e.Key is VirtualKey.Enter or VirtualKey.Escape)
            {
                if (e.Key == VirtualKey.Escape)
                    name.Text = group.Name;
                e.Handled = true;
                TileGrid.Focus(FocusState.Programmatic);
            }
        };
        Canvas.SetLeft(name, x - 4);
        Canvas.SetTop(name, y + 2);
        FrontLayer.Children.Add(name);

        // The handle: drag it to move the group, or click for the group's menu.
        var grip = new Button
        {
            Width = 32,
            Height = 30,
            Padding = new Thickness(0),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new FontIcon { Glyph = "\uE76F", FontSize = 14 },
            Opacity = 0.6,
            CanDrag = true,
        };
        string label = string.IsNullOrEmpty(group.Name) ? $"Group {number}" : group.Name;
        AutomationProperties.SetName(grip, $"{label} options");
        ToolTipService.SetToolTip(grip, "Drag to move the group");
        grip.DragStarting += (_, e) =>
        {
            _draggedGroup = group;
            e.Data.SetText(label);
            e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        };
        grip.DropCompleted += (_, _) => _draggedGroup = null;

        var menu = new MenuFlyout();
        menu.Items.Add(MenuContext.MenuItem("Name group", "", () => name.Focus(FocusState.Programmatic)));
        if (previous is { } up)
            menu.Items.Add(MenuContext.MenuItem("Move group up", "", () => MoveGroup(group, up)));
        if (next is { } down)
            menu.Items.Add(MenuContext.MenuItem("Move group down", "", () => MoveGroup(group, down)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuContext.MenuItem("Unpin group from Start", "", MenuContext.AfterMenu(() => UnpinGroup(group))));
        grip.Flyout = menu;

        Canvas.SetLeft(grip, x + width - 34);
        Canvas.SetTop(grip, y + 4);
        FrontLayer.Children.Add(grip);
    }

    /// <summary>The band an open folder's apps sit in, with a notch pointing at the folder.</summary>
    private void AddBand(AppEntry folder, double x, double width, double top, double height, double notchX)
    {
        var brush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Wash(0x18));
        // Wider than the group, as on Windows 10, so the apps inside have room at the sides.
        var band = new Border { Width = width + 2 * BandPad, Height = height, CornerRadius = new CornerRadius(4), Background = brush };
        Canvas.SetLeft(band, x - BandPad);
        Canvas.SetTop(band, top);
        BackLayer.Children.Add(band);

        var notch = new Microsoft.UI.Xaml.Shapes.Polygon { Fill = brush };
        notch.Points.Add(new Windows.Foundation.Point(notchX - 9, top));
        notch.Points.Add(new Windows.Foundation.Point(notchX, top - 8));
        notch.Points.Add(new Windows.Foundation.Point(notchX + 9, top));
        BackLayer.Children.Add(notch);

        // The folder's name at the top of the band: a label, edited in place once clicked. It
        // spans the tiles exactly (their 2 px margins in from the group's edges).
        double left = x + 2, nameWidth = width - 4, nameTop = top + 6;
        var transparent = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var padding = new Thickness(8, 5, 8, 6);
        var label = new Button
        {
            Content = new TextBlock { Text = folder.Name, TextTrimming = TextTrimming.CharacterEllipsis },
            Width = nameWidth,
            Height = 32,
            Padding = padding,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = transparent,
            BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(label, "Folder name: " + folder.Name);
        ToolTipService.SetToolTip(label, "Rename folder");
        Canvas.SetLeft(label, left);
        Canvas.SetTop(label, nameTop);
        FrontLayer.Children.Add(label);
        _folderLabel = label;

        label.Click += (_, _) =>
        {
            var box = new TextBox
            {
                Text = folder.Name,
                Width = nameWidth,
                Height = 32,
                Padding = padding,
                PlaceholderText = "Name folder",
                IsSpellCheckEnabled = false,
            };
            AutomationProperties.SetName(box, "Folder name");
            bool cancelled = false;
            box.KeyDown += (_, e) =>
            {
                if (e.Key is VirtualKey.Enter or VirtualKey.Escape)
                {
                    // Escape only leaves the box here, without closing the folder or the menu.
                    cancelled = e.Key == VirtualKey.Escape;
                    e.Handled = true;
                    label.Visibility = Visibility.Visible; // (Collapsed, it can't take focus;
                    label.UpdateLayout();                  // nor shown but not yet laid out.)
                    label.Focus(FocusState.Keyboard);
                }
            };
            box.LostFocus += (_, _) =>
            {
                FrontLayer.Children.Remove(box);
                label.Visibility = Visibility.Visible;
                if (!cancelled && box.Text.Trim() is { Length: > 0 } text && text != folder.Name)
                {
                    ((TextBlock)label.Content).Text = text;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        bool focused = label.FocusState != FocusState.Unfocused;
                        _context.State.RenameFolder(folder.ParsingName, text);
                        if (!focused)
                            return;
                        // The band was drawn anew: keep focus on its name.
                        _folderLabel?.UpdateLayout();
                        _folderLabel?.Focus(FocusState.Keyboard);
                    });
                }
            };
            Canvas.SetLeft(box, left);
            Canvas.SetTop(box, nameTop);
            FrontLayer.Children.Add(box);
            label.Visibility = Visibility.Collapsed;
            box.Loaded += (_, _) =>
            {
                box.Focus(FocusState.Keyboard);
                box.SelectAll();
            };
        };
    }

    private void MoveGroup(TileGroup group, int to)
    {
        var groups = _context.State.State.TileGroups;
        if (!groups.Remove(group))
            return;
        groups.Insert(Math.Clamp(to, 0, groups.Count), group);
        _context.State.TilesChanged();
    }

    private void UnpinGroup(TileGroup group)
    {
        // By id, folders whole: some of its apps may not be installed right now.
        var state = _context.State.State;
        _context.UndoablePins(group.Name.Length > 0 ? $"{group.Name} unpinned" : "Group unpinned", () =>
        {
            foreach (var place in group.Tiles)
            {
                state.Pins?.RemoveAll(p => string.Equals(p, place.Id, StringComparison.OrdinalIgnoreCase));
                state.Folders.Remove(place.Id);
            }
            _context.State.TilesChanged();
        });
    }

    private void ToggleFolder(AppEntry folder)
    {
        _openFolder = _openFolder == folder.ParsingName ? null : folder.ParsingName;
        RebuildTiles();
        // The tiles were made anew: keep focus on the folder rather than whatever comes next.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_tiles.FirstOrDefault(t => t.App.ParsingName == folder.ParsingName && t.InFolder is null) is { } tile &&
                TileGrid.ContainerFromItem(tile) is Control container)
                container.Focus(FocusState.Programmatic);
        });
    }

    private void OnTileClick(object sender, ItemClickEventArgs e)
    {
        if (_context.Selection.HandleClick(sender, e))
            return;
        if (e.ClickedItem is not Tile tile)
            return;
        if (tile.IsFolder)
            ToggleFolder(tile.App);
        else
            _context.LaunchApp(tile.App);
    }

    private void OnTileContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        var tile = e.OriginalSource switch
        {
            SelectorItem { Content: Tile t } => t,
            FrameworkElement { DataContext: Tile t } => t,
            _ => null,
        };
        if (tile is null)
            return;
        e.Handled = true;
        var target = (FrameworkElement)e.OriginalSource;
        Windows.Foundation.Point? point = e.TryGetPosition(target, out var p) ? p : null;
        if (_context.ShowSelectionMenu(target, point))
            return;
        _context.ShowAppMenu(tile.App, target, point, inPinned: true, extra: menu =>
        {
            _context.AddSelect(menu, target);
            // Tiles have places, not an order: "Move to front" means nothing here.
            if (menu.Items.OfType<MenuFlyoutItem>().FirstOrDefault(i => i.Text == "Move to front") is { } front)
                menu.Items.Remove(front);
            if (tile.IsFolder && menu.Items.OfType<MenuFlyoutItem>().FirstOrDefault(i => i.Text == "Open") is { } open)
            {
                // Open in place, under the tile, rather than the Windows 11 pop-up.
                int at = menu.Items.IndexOf(open);
                menu.Items.RemoveAt(at);
                bool isOpen = _openFolder == tile.App.ParsingName;
                menu.Items.Insert(at, MenuContext.MenuItem(isOpen ? "Close" : "Open", "", () => ToggleFolder(tile.App)));
            }
            if (tile.InFolder is not null)
                menu.Items.Insert(0, MenuContext.MenuItem("Remove from folder", "\uE8F4", MenuContext.AfterMenu(() => _context.State.RemoveFromFolder(tile.App))));
            var resize = new MenuFlyoutSubItem { Text = "Resize", Icon = new FontIcon { Glyph = "" } };
            foreach (string size in TileSizes)
            {
                var item = new RadioMenuFlyoutItem { Text = size, GroupName = "TileSize", IsChecked = size == tile.Size };
                item.Click += (_, _) => _context.State.SetTileSize(tile.App, size);
                resize.Items.Add(item);
            }
            // Next to Unpin, where Windows 10 had it.
            int index = menu.Items.IndexOf(menu.Items.OfType<MenuFlyoutItem>()
                .FirstOrDefault(i => i.Text is "Unpin from Start" or "Ungroup"));
            menu.Items.Insert(index >= 0 ? index + 1 : menu.Items.Count, resize);
        });
    }

    /// <summary>For several selected tiles: one size for all of them.</summary>
    private IEnumerable<BulkAction> SelectedTileActions(IReadOnlyList<object> items)
    {
        var tiles = items.OfType<Tile>().ToList();
        if (tiles.Count == 0)
            yield break;
        string? common = tiles.All(t => t.Size == tiles[0].Size) ? tiles[0].Size : null;
        yield return new BulkAction("Resize", "", null, TileSizes.Select(size => new BulkAction(size, "", () =>
        {
            _context.Selection.End();
            foreach (var tile in tiles)
                _context.State.SetTileSize(tile.App, size);
        }) { IsChecked = size == common }).ToList());
    }

    // Dragging -----------------------------------------------------------------------------------

    /// <summary>
    /// The apps being dragged (tiles, or apps from the lists), in the order they're listed, with
    /// their tile sizes.
    /// </summary>
    private List<(AppEntry App, string? FromFolder, int W, int H)> Dragged()
    {
        var apps = new List<(AppEntry, string?, int, int)>();
        foreach (var item in DraggedItems())
        {
            var (app, from) = item switch
            {
                Tile t => (t.App, t.InFolder),
                AppEntry a => (a, null),
                SearchResult { App: { } a } => (a, null),
                _ => ((AppEntry?)null, (string?)null),
            };
            if (app is null)
                continue;
            var (w, h) = SizeOf(app.ParsingName);
            apps.Add((app, from, w, h));
        }
        return apps;
    }

    private List<object> DraggedItems()
    {
        if (_context.DraggedItem is not { } item)
            return [];
        // Dragging one of several selected items brings them all.
        if (_context.Selection.List is not { } list || !_context.Selection.IsSelected(item))
            return [item];
        var selected = _context.Selection.Items.ToHashSet();
        return list.Items.Where(selected.Contains).ToList();
    }

    private DropTarget? Locate(Windows.Foundation.Point p)
    {
        double groupPx = GroupWidth * Tile.Cell;
        // The group under the pointer. A little past its tiles still counts, to add to its end.
        GroupBox? Under(double past) => _boxes.FirstOrDefault(b =>
            p.X >= b.X && p.X < b.X + groupPx && p.Y >= b.Y && p.Y < b.Y + b.Height + past);

        if (_draggedGroup is { } moving)
        {
            var over = Under(0) ?? Under(Tile.Cell);
            if (over is null || over.Group == moving)
                return null;
            return new DropTarget("Group", over.Index, 0, 0, null, new(over.X, over.Y, groupPx, HeaderHeight), "Move group here");
        }

        var dragged = Dragged();
        if (dragged.Count == 0)
            return null;
        var d = dragged[0]; // The rest go after it.
        // Between two groups, the nearer one's tiles: the end of the one above, or the start of
        // the one below, whose name is in between.
        var box = Under((GroupSpacing + HeaderHeight) / 2) ?? Under(Tile.Cell);

        // Onto the middle of another tile: a folder, as on Windows 10.
        if (!dragged.Any(a => a.App.IsFolder))
        {
            foreach (var tile in _tiles)
            {
                if (tile.InFolder is not null || dragged.Any(a => a.App == tile.App))
                    continue;
                var r = new Windows.Foundation.Rect(tile.X, tile.Y, tile.PixelWidth + 4, tile.PixelHeight + 4);
                if (p.X > r.X + r.Width / 4 && p.X < r.Right - r.Width / 4 && p.Y > r.Y + r.Height / 4 && p.Y < r.Bottom - r.Height / 4)
                {
                    if (tile.IsFolder && dragged.All(a => a.FromFolder == tile.App.ParsingName))
                        break; // Already in it.
                    return new DropTarget("Folder", -1, 0, 0, tile.App.ParsingName, r,
                        tile.IsFolder ? $"Add to {tile.App.Name}" : "Create folder");
                }
            }
        }

        int width = GroupWidth;
        if (box is not null)
        {
            // Into an open folder's band: add it to that folder.
            if (box.FolderId is { } folderId && p.Y >= box.BandTop && p.Y < box.BandTop + box.BandHeight)
            {
                if (dragged.Any(a => a.App.IsFolder) || dragged.All(a => a.FromFolder == folderId))
                    return null;
                return new DropTarget("Folder", -1, 0, 0, folderId, new(box.X, box.BandTop, groupPx, box.BandHeight), "Add to folder");
            }
            double localY = p.Y - box.TilesTop;
            if (box.FolderId is not null && p.Y >= box.BandTop + box.BandHeight)
                localY -= box.Shift;
            int col = Column(box.X);
            int row = Math.Max(0, TileBoard.Align((int)Math.Round(localY / Tile.Cell - d.H / 2.0), d.W));
            if (p.Y >= box.Y + box.Height)
                row = TileBoard.Align(TileBoard.Rows(box.Group, SizeOf) + (d.W == 1 ? 0 : 1), d.W); // Past its tiles: a new row.
            double y = box.TilesTop + row * Tile.Cell + (row >= box.FolderBottom ? box.Shift : 0);
            return new DropTarget("Place", box.Index, col, row, null,
                new(box.X + col * Tile.Cell, y, d.W * Tile.Cell, d.H * Tile.Cell),
                _context.State.IsPinned(d.App) && d.FromFolder is null ? "Move here" : "Pin to Start");
        }
        // Past the groups: a new one, shown where it will be, in the column with the most room.
        double top = _columnBottoms.Min(), pitch = groupPx + _groupGap;
        double groupX = Array.IndexOf(_columnBottoms, top) * pitch;
        int newCol = Column((int)(p.X / pitch) * pitch);
        return new DropTarget("Place", int.MaxValue, newCol, 0, null,
            new(groupX + newCol * Tile.Cell, top + HeaderHeight, d.W * Tile.Cell, d.H * Tile.Cell), "New group");

        int Column(double left) =>
            Math.Clamp(TileBoard.Align((int)Math.Round((p.X - left) / Tile.Cell - d.W / 2.0), d.W), 0, width - d.W);
    }

    private void OnBoardDragOver(object sender, DragEventArgs e)
    {
        var target = Locate(e.GetPosition(TileGrid));
        if (target is null)
        {
            HideMarker();
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
            return;
        }
        var requested = e.DataView.RequestedOperation;
        e.AcceptedOperation = requested.HasFlag(Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move)
            ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move
            : Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        e.DragUIOverride.Caption = target.Caption;
        e.DragUIOverride.IsGlyphVisible = false;
        ShowMarker(target.Marker);
    }

    private void OnBoardDragLeave(object sender, DragEventArgs e) => HideMarker();

    private void OnBoardDrop(object sender, DragEventArgs e)
    {
        HideMarker();
        var target = Locate(e.GetPosition(TileGrid));
        var state = _context.State;
        if (target is null)
            return;
        if (target.Kind == "Group" && _draggedGroup is { } group)
        {
            _draggedGroup = null;
            MoveGroup(group, target.Group);
            return;
        }
        var apps = Dragged().Select(d => d.App).ToList();
        if (apps.Count == 0)
            return;
        _context.Selection.End();
        if (target.Kind == "Folder" && target.Pin is { } pin)
        {
            foreach (var app in apps)
            {
                state.GroupWith(pin, app);
                // Two apps made a new folder: the rest go in that.
                if (!StateStore.IsFolderId(pin))
                    pin = state.FolderOf(app) ?? pin;
            }
            return;
        }
        // Make them pins of their own first (out of their folder, or newly pinned), then place them.
        foreach (var app in apps.Where(a => !a.IsFolder))
        {
            if (state.FolderOf(app) is not null)
                state.RemoveFromFolder(app);
            else if (!state.IsPinned(app))
                state.Pin(app);
        }
        TileBoard.Place(state.State.TileGroups, apps.Select(a => a.ParsingName).ToList(), target.Group, target.Col, target.Row, SizeOf, GroupWidth);
        state.TilesChanged();
    }

    private void ShowMarker(Windows.Foundation.Rect r)
    {
        if (_marker is null)
        {
            _marker = new Microsoft.UI.Xaml.Shapes.Rectangle
            {
                RadiusX = 4,
                RadiusY = 4,
                StrokeThickness = 2,
                Stroke = new Microsoft.UI.Xaml.Media.SolidColorBrush(Accent(0xFF)),
                Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Accent(0x30)),
                IsHitTestVisible = false,
            };
            FrontLayer.Children.Add(_marker);
        }
        _marker.Visibility = Visibility.Visible;
        _marker.Width = r.Width - 4;
        _marker.Height = r.Height - 4;
        Canvas.SetLeft(_marker, r.X + 2);
        Canvas.SetTop(_marker, r.Y + 2);
        // A new group below everything may need more board.
        if (r.Bottom + 8 > Board.Height)
            Board.Height = r.Bottom + 8;
    }

    private void HideMarker()
    {
        if (_marker is not null)
            _marker.Visibility = Visibility.Collapsed;
    }
    // ---------------------------------------------------------------------------------------------
    // Rail
    // ---------------------------------------------------------------------------------------------

    private void BuildRail()
    {
        _railPicture = new PersonPicture { Width = 24, Height = 24 };
        _railUserName = RailLabel(Environment.UserName);
        var user = RailButton(_railPicture, _railUserName, null);
        user.Flyout = _context.UserMenu(FlyoutPlacementMode.RightEdgeAlignedBottom);
        AutomationProperties.SetName(user, "Account");

        RailButtons.Children.Add(user);
        RailButtons.Children.Add(FolderButton("Documents", "", FooterFolder.Documents));
        RailButtons.Children.Add(FolderButton("Pictures", "", FooterFolder.Pictures));
        RailButtons.Children.Add(RailButton("Settings", "", () => _context.OpenUri("ms-settings:")));
        var power = RailButton("Power", "", null);
        power.Flyout = _context.PowerMenu(FlyoutPlacementMode.RightEdgeAlignedBottom);
        RailButtons.Children.Add(power);
    }

    private Button FolderButton(string text, string glyph, FooterFolder folder)
    {
        var button = RailButton(text, glyph, () => _context.OpenFolder(folder));
        _context.AttachFolder(button, MenuContext.FolderPath(folder));
        return button;
    }

    private Button RailButton(string text, string glyph, Action? action) =>
        RailButton(new FontIcon { Glyph = glyph, FontSize = 16, Width = 24 }, RailLabel(text), action);

    private Button RailButton(FrameworkElement icon, TextBlock label, Action? action)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Padding = new Thickness(10, 0, 10, 0) };
        content.Children.Add(icon);
        content.Children.Add(label);
        // Set here rather than from the XAML style: resource lookups don't survive trimming.
        var button = new Button
        {
            Content = content,
            MinHeight = 44,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(button, label.Text);
        ToolTipService.SetToolTip(button, label.Text);
        if (action is not null)
            button.Click += (_, _) => action();
        return button;
    }

    private TextBlock RailLabel(string text)
    {
        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        _railLabels.Add(label);
        return label;
    }

    private void OnExpandClick(object sender, RoutedEventArgs e) => SetRailOpen(!_railOpen);

    private void SetRailOpen(bool open)
    {
        _railOpen = open;
        Rail.Width = open ? 240 : 52;
        RailBackground.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        StartLabel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        foreach (var label in _railLabels)
            label.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        string action = open ? "Collapse" : "Expand";
        AutomationProperties.SetName(ExpandButton, action);
        ToolTipService.SetToolTip(ExpandButton, action);
    }

    private void ShowUser()
    {
        if (_context.User is not { } user || _railPicture is null || _railUserName is null)
            return;
        _railUserName.Text = user.DisplayName;
        _railPicture.DisplayName = user.DisplayName;
        if (user.PicturePath is { } path && _railPicture.ProfilePicture is null)
            _railPicture.ProfilePicture = new BitmapImage(new Uri(path)) { DecodePixelWidth = 48 };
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
        if (e.Key == VirtualKey.Down)
            e.Handled = AllApps.FocusFirst();
    }
}
