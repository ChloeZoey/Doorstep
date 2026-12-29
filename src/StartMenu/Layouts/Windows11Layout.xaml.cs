using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.System;
using Doorstep.Apps;
using Doorstep.Search;
using Doorstep.Settings;

namespace Doorstep.Layouts;

/// <summary>The Windows 11 Start menu, as Windows ships it.</summary>
public sealed partial class Windows11Layout : UserControl, IStartLayout
{
    private enum Pane { Home, AllApps, Search }

    private readonly MenuContext _context;
    private readonly SearchController _search;
    private Pane _view = Pane.Home;
    private Pane _viewBeforeSearch = Pane.Home;

    internal Windows11Layout(MenuContext context)
    {
        _context = context;
        InitializeComponent();

        PinnedGrid.ItemsSource = context.Pinned;
        context.Pinned.CollectionChanged += OnPinnedChanged;
        context.Recommended.Changed += RefreshRecommended;
        AllApps.Attach(context);
        Footer.Attach(context);
        context.AttachDrag(PinnedGrid, reorders: true);
        context.AttachFolderDrop(PinnedGrid);
        context.AttachDrag(RecommendedGrid);

        _search = new SearchController(context, SearchBoxElement, SearchView);
        _search.ActiveChanged += OnSearchActiveChanged;
        context.AppsChanged += OnAppsChanged;

        OnPinnedChanged(null, null);
        RefreshRecommended();
        ApplySettings();
    }

    public FrameworkElement View => this;
    public TextBox SearchBox => SearchBoxElement;

    public void Detach()
    {
        _context.Pinned.CollectionChanged -= OnPinnedChanged;
        _context.Recommended.Changed -= RefreshRecommended;
        _context.AppsChanged -= OnAppsChanged;
        AllApps.Detach();
        Footer.Detach();
        _search.Reset();
    }

    public void OnShowing() => SearchBoxElement.Focus(FocusState.Programmatic);

    public void Reset(StartPage startPage)
    {
        _search.Reset();
        SetView(startPage == StartPage.AllApps ? Pane.AllApps : Pane.Home, animate: false);
        HomeView.ChangeView(null, 0, null, disableAnimation: true);
        AllApps.Reset();
    }

    public bool HandleEscape() => false;

    public void SetStatus(string text) => Footer.SetStatus(text);

    public void ApplySettings()
    {
        var layout = _context.S.Layout;
        string tileTemplate = layout.IconSize switch
        {
            IconSize.Small => "AppTileSmall",
            IconSize.Large => "AppTileLarge",
            _ => "AppTileMedium",
        };
        var template = (DataTemplate)LayoutRoot.Resources[tileTemplate];
        if (PinnedGrid.ItemTemplate != template)
            PinnedGrid.ItemTemplate = template;
        ApplyPinnedColumns();
        RecommendedSection.Visibility = layout.ShowRecommended ? Visibility.Visible : Visibility.Collapsed;
        RefreshRecommended();
        Footer.ApplySettings();
        _search.Refresh();
    }

    // Both sections add columns as the menu widens. Their panels are made when their first items
    // arrive, which can be after the last size change, so they're sized on load and on resize.
    private ItemsWrapGrid? _pinnedPanel;

    private const double RecommendedMinColumnWidth = 280;

    private void OnPinnedPanelLoaded(object sender, RoutedEventArgs e)
    {
        _pinnedPanel = sender as ItemsWrapGrid;
        ApplyPinnedColumns();
    }

    private void OnHomeSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyPinnedColumns();
        SizeRecommendedColumns();
    }

    /// <summary>
    /// As many tiles across as fit (at least three). Tiles are their usual width, or squeezed a
    /// little closer together (down to MinTileShare of it) when that fits one more column.
    /// </summary>
    private void ApplyPinnedColumns()
    {
        double tile = _context.S.Layout.IconSize switch
        {
            IconSize.Small => 78,
            IconSize.Large => 104,
            _ => 90,
        };
        double width = HomeContent.ActualWidth - 20; // The pinned header's indent.
        if (_pinnedPanel is not { } panel)
            return;
        if (width <= 0)
        {
            panel.ItemWidth = tile;
            return;
        }
        int roomy = (int)(width / tile);
        int columns = Math.Max(3, Math.Min(roomy + 1, (int)(width / (tile * MinTileShare))));
        panel.MaximumRowsOrColumns = columns;
        panel.ItemWidth = Math.Clamp(Math.Floor(width / columns), tile * MinTileShare, tile);
    }

    private const double MinTileShare = 0.85;

    private void OnAppsChanged()
    {
        OnPinnedChanged(null, null);
        _search.Refresh();
    }

    private void OnPinnedChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs? e) =>
        PinnedEmptyText.Visibility = _context.Pinned.Count == 0 && _context.Catalog.Apps.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;

    // ---------------------------------------------------------------------------------------------
    // Views
    // ---------------------------------------------------------------------------------------------

    private void SetView(Pane view, bool animate = true)
    {
        if (_view == view)
            return;
        bool forward = view > _view;
        _view = view;

        HomeView.Visibility = view == Pane.Home ? Visibility.Visible : Visibility.Collapsed;
        AllAppsView.Visibility = view == Pane.AllApps ? Visibility.Visible : Visibility.Collapsed;
        SearchView.Visibility = view == Pane.Search ? Visibility.Visible : Visibility.Collapsed;

        if (animate && _context.AnimationsOn)
        {
            UIElement incoming = view switch
            {
                Pane.Home => HomeView,
                Pane.AllApps => AllAppsView,
                _ => SearchView,
            };
            AnimateIn(incoming, forward ? 32 : -32);
        }
    }

    internal static void AnimateIn(UIElement element, double fromX)
    {
        if (element.RenderTransform is not TranslateTransform translate)
            element.RenderTransform = translate = new TranslateTransform();

        var slide = new DoubleAnimation
        {
            From = fromX,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 },
        };
        Storyboard.SetTarget(slide, translate);
        Storyboard.SetTargetProperty(slide, "X");

        var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(120) };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var storyboard = new Storyboard();
        storyboard.Children.Add(slide);
        storyboard.Children.Add(fade);
        storyboard.Begin();
    }

    private void OnAllAppsClick(object sender, RoutedEventArgs e) => SwapView(Pane.AllApps, AllAppsButton, BackButton);

    private void OnBackClick(object sender, RoutedEventArgs e) => SwapView(Pane.Home, BackButton, AllAppsButton);

    /// <summary>
    /// The button pressed goes away with its view. If it had the focus, the one in its place gets
    /// it: XAML would pick the first button left, the account one, with a focus rectangle.
    /// </summary>
    private void SwapView(Pane view, Button pressed, Button twin)
    {
        var focus = pressed.FocusState;
        SetView(view);
        if (focus != FocusState.Unfocused)
            twin.Focus(focus);
    }

    private void OnSearchActiveChanged(bool active)
    {
        if (active)
        {
            _viewBeforeSearch = _view;
            SetView(Pane.Search, animate: false);
        }
        else if (_view == Pane.Search)
        {
            SetView(_viewBeforeSearch, animate: false);
        }
    }

    private void OnSearchPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_search.IsActive)
        {
            bool elevate = IsDown(VirtualKey.Control) && IsDown(VirtualKey.Shift);
            e.Handled = _search.HandleKey(e.Key, elevate);
            return;
        }
        // Down from the empty box steps into the pinned grid or the app list.
        if (e.Key == VirtualKey.Down)
        {
            bool moved = _view == Pane.AllApps
                ? AllApps.FocusFirst()
                : PinnedGrid.ContainerFromIndex(0) is Control first && first.Focus(FocusState.Keyboard);
            e.Handled = moved;
        }
    }

    internal static bool IsDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    // ---------------------------------------------------------------------------------------------
    // Pinned and Recommended
    // ---------------------------------------------------------------------------------------------

    private void OnAppClick(object sender, ItemClickEventArgs e)
    {
        if (_context.Selection.HandleClick(sender, e))
            return;
        if (e.ClickedItem is AppEntry app)
            _context.LaunchApp(app);
    }

    private void OnPinnedContextRequested(UIElement sender, ContextRequestedEventArgs e) =>
        _context.OnAppContextRequested(e, inPinned: true);

    private void OnPinnedDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) =>
        _context.State.ReorderPins(_context.Pinned.Select(a => a.ParsingName));

    private void RefreshRecommended()
    {
        var recommended = _context.Recommended;
        var items = recommended.Items;
        if (!ReferenceEquals(RecommendedGrid.ItemsSource, items))
            RecommendedGrid.ItemsSource = items;
        bool trackingOff = _context.S.Recommended.RecentFiles && recommended.WindowsTrackingOff;
        RecommendedEmptyText.Text = trackingOff
            ? "Windows isn't keeping a list of recently opened files, so there are none to show."
            : "Files you open and apps you install will show up here.";
        RecommendedEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentTrackingLink.Visibility = items.Count == 0 && trackingOff ? Visibility.Visible : Visibility.Collapsed;
        RecommendedGrid.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnRecentTrackingLinkClick(object sender, RoutedEventArgs e) => _context.OpenUri("ms-settings:personalization-start");

    // Two columns, each half the width. The panel is made when the first items arrive, which can
    // be after the grid's last size change, so it's sized both when it loads and on every resize.
    private ItemsWrapGrid? _recommendedPanel;

    private void OnRecommendedPanelLoaded(object sender, RoutedEventArgs e)
    {
        _recommendedPanel = sender as ItemsWrapGrid;
        SizeRecommendedColumns();
    }


    /// <summary>Two columns, and more once each can still be at least RecommendedMinColumnWidth wide.</summary>
    private void SizeRecommendedColumns()
    {
        double width = HomeContent.ActualWidth;
        if (_recommendedPanel is not { } panel || width <= 0)
            return;
        int columns = Math.Max(2, (int)(width / RecommendedMinColumnWidth));
        panel.MaximumRowsOrColumns = columns;
        panel.ItemWidth = Math.Floor(width / columns);
    }

    private void OnRecommendedClick(object sender, ItemClickEventArgs e)
    {
        if (_context.Selection.HandleClick(sender, e))
            return;
        if (e.ClickedItem is SearchResult result)
            _context.Activate(result);
    }

    private void OnRecommendedContextRequested(UIElement sender, ContextRequestedEventArgs e) =>
        _context.OnResultContextRequested(e, inRecommended: true);
}
