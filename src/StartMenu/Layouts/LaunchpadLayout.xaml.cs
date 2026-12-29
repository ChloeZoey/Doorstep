using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.System;
using Doorstep.Apps;
using Doorstep.Controls;
using Doorstep.Settings;

namespace Doorstep.Layouts;

/// <summary>Inspired by macOS Launchpad: all apps, full screen, in pages, with folders.</summary>
public sealed partial class LaunchpadLayout : UserControl, IStartLayout
{
    /// <summary>
    /// Per density: the most columns and rows a page has, the smallest a cell may get, and the
    /// icon size. Spacious is close to macOS (7 × 5 on a laptop); compact fits all it can.
    /// </summary>
    private static (int MaxColumns, int MaxRows, double MinWidth, double MinHeight, double Icon, double Font) Density(LaunchpadDensity density) => density switch
    {
        LaunchpadDensity.Spacious => (7, 4, 176, 170, 84, 14),
        LaunchpadDensity.Comfortable => (9, 5, 150, 146, 68, 13),
        _ => (int.MaxValue, int.MaxValue, 140, 132, 60, 13),
    };

    private double _cellWidth = 140, _cellHeight = 132; // Item plus its margins.
    private Windows.Foundation.Size _hostSize;
    private readonly MenuContext _context;
    private readonly SearchController _search;
    private List<AppEntry> _all = [];
    private int _pinnedCount;
    private int _page;
    private int _columns = 1, _rows = 1;
    private bool _turning;

    internal LaunchpadLayout(MenuContext context)
    {
        _context = context;
        InitializeComponent();

        context.Pinned.CollectionChanged += OnPinnedChanged;
        context.AppsChanged += OnAppsChanged;

        _search = new SearchController(context, SearchBoxElement, SearchView);
        _search.ActiveChanged += _ => UpdatePanes();

        Footer.MakePlain(new Thickness(0));
        Footer.Attach(context);
        var recent = MenuFooter.IconButton("", "Recent files");
        var cascade = new CascadeMenu(context);
        recent.Click += (_, _) => cascade.Show(recent, context.RecentItems(),
            placement: Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedRight);
        Footer.AddButton(recent);
        var settings = MenuFooter.IconButton("", "Start menu settings");
        settings.Click += (_, _) => context.OpenStartSettings();
        Footer.AddButton(settings);

        context.AttachDrag(PageGrid, reorders: true);
        context.AttachFolderDrop(PageGrid);

        ApplySettings();
        Rebuild();
    }

    public FrameworkElement View => this;
    public TextBox SearchBox => SearchBoxElement;

    public void Detach()
    {
        _context.Pinned.CollectionChanged -= OnPinnedChanged;
        _context.AppsChanged -= OnAppsChanged;
        Footer.Detach();
        _search.Reset();
    }

    public void OnShowing() => SearchBoxElement.Focus(FocusState.Programmatic);

    public void Reset(StartPage startPage)
    {
        _search.Reset();
        ShowPage(0, animate: false);
        UpdatePanes();
    }

    public bool HandleEscape() => false;

    public void ApplySettings()
    {
        MenuTint.Visibility = _context.S.Layout.AccentTint ? Visibility.Visible : Visibility.Collapsed;
        AppEntry.LargeIconSize = Density(_context.S.Layout.LaunchpadDensity).Icon;
        _context.UseIconSize(AppEntry.LargeIconSize);
        _search.Refresh();
        Footer.ApplySettings();
        Relayout();
    }

    public void SetStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------------------------------------------------------------------------------------------
    // Pages
    // ---------------------------------------------------------------------------------------------

    private void OnPinnedChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs? e) => Rebuild();

    private void OnAppsChanged()
    {
        _search.Refresh();
        Rebuild();
    }

    /// <summary>Pinned apps and folders first, in your order; then every other app A to Z.</summary>
    private void Rebuild()
    {
        var pinned = _context.Pinned.ToList();
        var shown = new HashSet<AppEntry>(pinned.SelectMany(p => p.FolderApps ?? new[] { p }));
        _pinnedCount = pinned.Count;
        _all = pinned.Concat(_context.Catalog.Listing.InOrder.Where(a => !shown.Contains(a))).ToList();
        ShowPage(Math.Min(_page, PageCount - 1), animate: false);
    }

    private int PageSize => Math.Max(1, _columns * _rows);
    private int PageCount => Math.Max(1, (_all.Count + PageSize - 1) / PageSize);

    private void OnPageHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _hostSize = e.NewSize;
        Relayout();
    }

    /// <summary>Fits the density's grid to the screen, spreading the cells out evenly.</summary>
    private void Relayout()
    {
        if (_hostSize.Width <= 0 || _hostSize.Height <= 0)
            return;
        var d = Density(_context.S.Layout.LaunchpadDensity);
        int columns = Math.Clamp((int)(_hostSize.Width / d.MinWidth), 1, d.MaxColumns);
        int rows = Math.Clamp((int)(_hostSize.Height / d.MinHeight), 1, d.MaxRows);
        // Spread out, but not so far that the icons lose each other.
        double cellWidth = Math.Min(_hostSize.Width / columns, d.MinWidth * 1.6);
        double cellHeight = Math.Min(_hostSize.Height / rows, d.MinHeight * 1.35);
        bool sameGrid = columns == _columns && rows == _rows;
        if (sameGrid && cellWidth == _cellWidth && cellHeight == _cellHeight && d.Icon == _iconSize)
            return;
        int first = _page * PageSize; // Keep the same apps in view.
        (_columns, _rows, _cellWidth, _cellHeight, _iconSize, _fontSize) = (columns, rows, cellWidth, cellHeight, d.Icon, d.Font);
        PageGrid.Width = columns * cellWidth + 4;
        _page = sameGrid ? _page : first / PageSize;
        ShowPage(_page, animate: false, force: true);
    }

    private double _iconSize = 60, _fontSize = 13;

    /// <summary>Sizes each item for the density (the template can't bind to the layout).</summary>
    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer.ContentTemplateRoot is not FrameworkElement root)
            return;
        root.Width = _cellWidth - 8;
        root.Height = _cellHeight - 8;
        if (root.FindName("ItemIcon") is FrameworkElement icon)
        {
            icon.Width = icon.Height = _iconSize;
            // Icon and name together sit a little above the middle of the cell.
            icon.Margin = new Thickness(0, Math.Max(0, (_cellHeight - 8 - _iconSize - 44) / 2 - 14), 0, 0);
        }
        if (root.FindName("ItemName") is TextBlock name)
            name.FontSize = _fontSize;
    }

    private void ShowPage(int page, bool animate, int direction = 0, bool force = false)
    {
        page = Math.Clamp(page, 0, PageCount - 1);
        _page = page;
        if (PageGrid.ItemsPanelRoot is ItemsWrapGrid panel)
        {
            panel.MaximumRowsOrColumns = _columns;
            panel.ItemWidth = _cellWidth;
            panel.ItemHeight = _cellHeight;
        }
        if (force)
            PageGrid.ItemsSource = null; // Re-make the items at the new size.
        PageGrid.ItemsSource = _all.Skip(page * PageSize).Take(PageSize).ToList();
        BuildDots();
        if (animate && _context.AnimationsOn && direction != 0)
            Slide(direction);
    }

    /// <summary>The new page slides in from the side it comes from.</summary>
    private void Slide(int direction)
    {
        var storyboard = new Storyboard();
        var move = new DoubleAnimation
        {
            From = 60 * direction,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(move, PageTranslate);
        Storyboard.SetTargetProperty(move, "X");
        var fade = new DoubleAnimation { From = 0.3, To = 1, Duration = TimeSpan.FromMilliseconds(220) };
        Storyboard.SetTarget(fade, PageGrid);
        Storyboard.SetTargetProperty(fade, "Opacity");
        storyboard.Children.Add(move);
        storyboard.Children.Add(fade);
        storyboard.Begin();
    }

    private void Turn(int delta)
    {
        int target = Math.Clamp(_page + delta, 0, PageCount - 1);
        if (target != _page)
            ShowPage(target, animate: true, direction: Math.Sign(delta));
    }

    private readonly List<(Button Dot, Microsoft.UI.Xaml.Shapes.Ellipse Circle)> _dots = [];

    private void BuildDots()
    {
        // The dots there are stay: made anew, the one just pressed would lose the keyboard focus.
        int count = PageCount < 2 ? 0 : PageCount;
        while (_dots.Count > count)
        {
            _dots.RemoveAt(_dots.Count - 1);
            Dots.Children.RemoveAt(_dots.Count);
        }
        while (_dots.Count < count)
        {
            int index = _dots.Count;
            var circle = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8 };
            var dot = new Button
            {
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Content = circle,
            };
            dot.Click += (_, _) => ShowPage(index, animate: true, direction: Math.Sign(index - _page));
            _dots.Add((dot, circle));
            Dots.Children.Add(dot);
        }
        for (int i = 0; i < count; i++)
        {
            var (dot, circle) = _dots[i];
            circle.Fill = new SolidColorBrush(i == _page
                ? (ActualTheme == ElementTheme.Light ? Windows.UI.Color.FromArgb(0xC0, 0, 0, 0) : Windows.UI.Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF))
                : (ActualTheme == ElementTheme.Light ? Windows.UI.Color.FromArgb(0x40, 0, 0, 0) : Windows.UI.Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)));
            AutomationProperties.SetName(dot, $"Page {i + 1} of {count}" + (i == _page ? ", current" : ""));
        }
    }

    private void OnPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_search.IsActive || _turning)
            return;
        int delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        if (delta == 0)
            return;
        e.Handled = true;
        // One page per wheel gesture: a short pause between turns, as touchpads send many deltas.
        _turning = true;
        Turn(delta < 0 ? 1 : -1);
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(350);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => _turning = false;
        timer.Start();
    }

    /// <summary>Clicking empty space closes it, like Launchpad.</summary>
    private void OnBackgroundTapped(object sender, TappedRoutedEventArgs e)
    {
        for (var element = e.OriginalSource as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            // By reference where possible: under NativeAOT, elements made by templates can come
            // back typed as a base class (an item as SelectorItem), so type tests can miss.
            if (element is Microsoft.UI.Xaml.Controls.Primitives.SelectorItem or Microsoft.UI.Xaml.Controls.Primitives.ButtonBase ||
                element == SearchBoxElement || element == SearchView || element == Dots || element == Footer)
                return;
        }
        _context.Hide();
    }

    // The preview, as the grid takes these keys for itself when one of its icons has the focus.
    protected override void OnPreviewKeyDown(KeyRoutedEventArgs e)
    {
        if (!_search.IsActive && e.Key is VirtualKey.PageDown or VirtualKey.PageUp)
        {
            int focused = FocusManager.GetFocusedElement(XamlRoot) is Microsoft.UI.Xaml.Controls.Primitives.SelectorItem item
                ? PageGrid.IndexFromContainer(item) : -1;
            int page = _page;
            Turn(e.Key == VirtualKey.PageDown ? 1 : -1);
            if (focused >= 0 && _page != page)
            {
                // Onto the same spot of the new page: the icon that had the focus is gone.
                PageGrid.UpdateLayout();
                if (PageGrid.ContainerFromIndex(Math.Min(focused, PageGrid.Items.Count - 1)) is Control icon)
                    icon.Focus(FocusState.Keyboard);
            }
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    // ---------------------------------------------------------------------------------------------
    // Items
    // ---------------------------------------------------------------------------------------------

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (_context.Selection.HandleClick(sender, e))
            return;
        if (e.ClickedItem is AppEntry app)
            _context.LaunchApp(app);
    }

    private void OnItemContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        var app = e.OriginalSource switch
        {
            Microsoft.UI.Xaml.Controls.Primitives.SelectorItem { Content: AppEntry a } => a,
            FrameworkElement { DataContext: AppEntry a } => a,
            _ => null,
        };
        bool pinned = app is not null && _context.Pinned.Contains(app);
        _context.OnAppContextRequested(e, inPinned: pinned);
    }

    /// <summary>
    /// Moving apps among the pinned ones (the first stretch) reorders the pins, and pins any that
    /// weren't. Further along, the A to Z order stays.
    /// </summary>
    private void OnPageDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        var moved = args.Items.OfType<AppEntry>().ToList();
        if (moved.Count == 0 || PageGrid.ItemsSource is not List<AppEntry> page)
            return;
        var order = _all.Take(_page * PageSize).Concat(page).Concat(_all.Skip((_page + 1) * PageSize)).ToList();
        if (order.SequenceEqual(_all))
            return; // Dropped outside the menu, or let go where it was.
        // The pinned stretch, with room for the ones it gains.
        var unpinned = moved.Where(a => !_context.Pinned.Contains(a)).ToList();
        int end = _pinnedCount + unpinned.Count;
        if (moved.Any(a => order.IndexOf(a) is var index && (index < 0 || index >= end)))
        {
            Rebuild(); // Back where they belong.
            return;
        }
        foreach (var app in unpinned)
            _context.State.Pin(app);
        _context.State.ReorderPins(order.Take(end).Select(a => a.ParsingName));
    }

    // ---------------------------------------------------------------------------------------------
    // Search
    // ---------------------------------------------------------------------------------------------

    private void UpdatePanes()
    {
        bool searching = _search.IsActive;
        SearchView.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        PageGrid.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        Dots.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
    }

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
        if (e.Key == VirtualKey.Down && PageGrid.ContainerFromIndex(0) is Control first)
            e.Handled = first.Focus(FocusState.Keyboard);
    }
}
