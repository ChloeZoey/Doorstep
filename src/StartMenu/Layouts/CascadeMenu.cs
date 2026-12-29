using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Doorstep.Layouts;

/// <summary>An entry in a <see cref="CascadeMenu"/>: a command, or a folder that opens a submenu.</summary>
internal sealed class CascadeItem
{
    public required string Text { get; init; }
    public ImageSource? Image { get; init; }
    public string? Glyph { get; init; }
    public Action? Invoke { get; init; }

    /// <summary>Its right-click menu, shown at the given spot on the item.</summary>
    public Action<FrameworkElement, Windows.Foundation.Point?>? ContextMenu { get; init; }

    /// <summary>What dragging it out carries (see MenuContext.AttachDrag), if anything.</summary>
    public object? DragItem { get; init; }

    /// <summary>A folder's entries, made when the submenu first opens.</summary>
    public Func<IReadOnlyList<CascadeItem>>? Children { get; init; }

    public bool IsFolder => Children is not null;
}

/// <summary>
/// Cascading menus like Windows XP's All Programs: a list too tall for the screen continues in
/// a new column beside it instead of scrolling, and folders open submenus to the side. Only
/// more columns than the screen is wide scroll, sideways. Drawn like Windows 11 menus.
/// (MenuFlyout can only scroll.)
/// </summary>
internal sealed class CascadeMenu
{
    private const double ColumnWidth = 240;   // About what a column takes; it depends on the names.
    private const double ScrollBarHeight = 12;
    private const double ChromeHeight = 12;   // The menu's padding and border, top and bottom.
    private const double ScreenMargin = 8;
    private static readonly TimeSpan HoverDelay = TimeSpan.FromMilliseconds(300);

    private readonly MenuContext _context;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _hoverTimer;
    private readonly List<Level> _levels = [];
    private Button? _hoverTarget;
    private double _itemHeight = 32; // Taller with Windows' "Text size" turned up.
    private static Style? s_presenterStyle;

    /// <summary>
    /// One open menu. The root is a Flyout, so a click anywhere else closes the lot. Submenus are
    /// popups placed inside the menu they came from, like MenuFlyout's own submenus: a Flyout of
    /// their own would lay its light-dismiss layer over the menus behind it, and those would stop
    /// seeing the pointer until a click cleared it.
    /// </summary>
    private sealed class Level(int depth, Grid host)
    {
        public int Depth { get; } = depth;
        public Grid Host { get; } = host; // The menu's content; submenu popups live in it too.
        public Flyout? Flyout { get; init; }
        public Popup? Popup { get; init; }
        public Button? OpenFrom { get; set; }

        /// <summary>
        /// The popup this menu's submenus open in: one, made once and reused, as MenuFlyout does.
        /// Popups are only ever opened and closed, never taken out of the tree while the menu is
        /// up: the pointer may still be tracked in one, and removing it under the pointer can
        /// bring XAML down.
        /// </summary>
        public (Popup Popup, FlyoutPresenter Presenter)? Sub { get; set; }

        public void Hide()
        {
            Flyout?.Hide();
            if (Popup is { } popup)
                popup.IsOpen = false;
        }
    }

    public CascadeMenu(MenuContext context)
    {
        _context = context;
        _hoverTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _hoverTimer.Interval = HoverDelay;
        _hoverTimer.IsRepeating = false;
        _hoverTimer.Tick += (_, _) => OnHoverSettled();
    }

    public bool IsOpen => _levels.Count > 0;

    /// <summary>
    /// Opens the root menu beside <paramref name="anchor"/>: growing up from the anchor's bottom
    /// (All programs), or down from its top.
    /// </summary>
    public void Show(FrameworkElement anchor, IReadOnlyList<CascadeItem> items, bool downward = false,
        FlyoutPlacementMode? placement = null)
    {
        Close();
        _itemHeight = 12 + 20 * _context.TextScale;
        var room = _context.ScreenRoom(anchor);
        var roomX = _context.ScreenRoomX(anchor);
        OpenLevel(anchor, items, depth: 0,
            maxHeight: (downward ? room.Below : room.Above) - ScreenMargin,
            maxWidth: roomX.Left + anchor.ActualWidth + roomX.Right - 2 * ScreenMargin,
            placement ?? (downward ? FlyoutPlacementMode.RightEdgeAlignedTop : FlyoutPlacementMode.RightEdgeAlignedBottom));
    }

    public void Close()
    {
        _hoverTimer.Stop();
        if (_levels.Count > 0)
            _levels[0].Hide(); // Its Closed handler closes the submenus.
    }

    /// <summary>
    /// How many items a column holds, and whether there will be more columns than fit side by
    /// side: then a row makes way for the scroll bar, which would lie over the last one.
    /// </summary>
    private (int PerColumn, bool Scrolls) FitColumns(int count, double maxHeight, double maxWidth)
    {
        int rows = Math.Max(1, (int)Math.Floor((maxHeight - ChromeHeight) / _itemHeight));
        bool scrolls = Math.Ceiling((double)count / rows) * ColumnWidth > maxWidth;
        return (scrolls ? Math.Max(1, rows - 1) : rows, scrolls);
    }

    private void OpenLevel(FrameworkElement anchor, IReadOnlyList<CascadeItem> items, int depth, double maxHeight,
        double maxWidth, FlyoutPlacementMode placement)
    {
        var (perColumn, scrolls) = FitColumns(items.Count, maxHeight, maxWidth);
        var style = new Style(typeof(FlyoutPresenter)) { BasedOn = PresenterStyle() };
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, maxWidth));
        var flyout = new Flyout
        {
            Placement = placement,
            ShouldConstrainToRootBounds = false,
            FlyoutPresenterStyle = style,
            AreOpenCloseAnimationsEnabled = _context.AnimationsOn,
        };
        var host = new Grid();
        var level = new Level(depth, host) { Flyout = flyout };
        host.Children.Add(BuildColumns(items, perColumn, scrolls, level));
        flyout.Content = host;
        flyout.Closed += (_, _) => OnLevelClosed(level);
        CloseFrom(depth);
        _levels.Add(level);
        flyout.ShowAt(anchor);
    }

    private FrameworkElement BuildColumns(IReadOnlyList<CascadeItem> items, int perColumn, bool scrolls, Level level)
    {
        var columns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled,
            Margin = new Thickness(0, 0, 0, scrolls ? ScrollBarHeight : 0),
        };
        if (items.Count == 0)
        {
            columns.Children.Add(new TextBlock
            {
                Text = "(Empty)",
                Margin = new Thickness(12, 6, 12, 6),
                Opacity = 0.6,
            });
            return columns;
        }

        StackPanel? column = null;
        for (int i = 0; i < items.Count; i++)
        {
            if (i % perColumn == 0)
            {
                if (column is not null) // A thin rule between columns, as XP had.
                {
                    columns.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
                    {
                        Width = 1,
                        Margin = new Thickness(3, 2, 3, 2),
                        Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0x30, 0x80, 0x80, 0x80)),
                    });
                }
                column = new StackPanel { MinWidth = 200 };
                columns.Children.Add(column);
            }
            column!.Children.Add(BuildItem(items[i], level, columnIndex: i / perColumn));
        }
        return columns;
    }

    private Button BuildItem(CascadeItem item, Level level, int columnIndex)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (item.Image is { } image)
            grid.Children.Add(new Image { Source = image, Width = 16, Height = 16 });
        else if (item.Glyph is { } glyph)
            grid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16 });

        var text = new TextBlock
        {
            Text = item.Text,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 300,
        };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        if (item.IsFolder)
        {
            var chevron = new FontIcon { Glyph = "", FontSize = 12, Margin = new Thickness(8, 0, 0, 0) };
            Grid.SetColumn(chevron, 2);
            grid.Children.Add(chevron);
        }

        var button = new Button
        {
            Content = grid,
            Tag = item,
            Height = _itemHeight,
            Padding = new Thickness(11, 0, 11, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            DataContext = level,
        };
        AutomationProperties.SetName(button, item.Text);
        if (item.IsFolder)
            AutomationProperties.SetItemType(button, "folder");

        // (Enter on a folder goes into it, a click leaves the focus here.)
        button.Click += (_, _) => Activate(button, item, level, focusFirst: button.FocusState == FocusState.Keyboard);
        button.PointerEntered += (_, _) =>
        {
            // Like XP: resting on a folder opens it; resting on anything else closes what's open.
            _hoverTarget = button;
            _hoverTimer.Stop();
            _hoverTimer.Start();
        };
        button.KeyDown += (_, e) => OnItemKeyDown(button, item, level, columnIndex, e);
        if (item.ContextMenu is { } showMenu)
        {
            button.ContextRequested += (_, e) =>
            {
                e.Handled = true;
                _hoverTimer.Stop();
                showMenu(button, e.TryGetPosition(button, out var p) ? p : null);
            };
        }
        if (item.DragItem is { } dragItem)
            _context.AttachDrag(button, () => dragItem);
        if (item.Invoke is null && !item.IsFolder)
            button.IsEnabled = false; // A note, like "No recent files".
        return button;
    }

    private void OnHoverSettled()
    {
        if (_hoverTarget is not { Tag: CascadeItem item, DataContext: Level level } button || !_levels.Contains(level))
            return;
        if (item.IsFolder)
        {
            if (level.OpenFrom != button)
                OpenSubmenu(button, item, level);
        }
        else
        {
            CloseFrom(level.Depth + 1);
        }
    }

    private void Activate(Button button, CascadeItem item, Level level, bool focusFirst)
    {
        _hoverTimer.Stop();
        if (item.IsFolder)
        {
            if (level.OpenFrom != button)
                OpenSubmenu(button, item, level);
            if (focusFirst)
                FocusFirstIn(level.Depth + 1);
            return;
        }
        Close();
        item.Invoke?.Invoke();
    }

    private void OpenSubmenu(Button from, CascadeItem item, Level parent)
    {
        var children = item.Children!();
        var room = _context.ScreenRoom(from);
        var roomX = _context.ScreenRoomX(from);
        const double Chrome = 5; // The menu's border and padding.
        // As wide as the roomier side allows, but always enough for one column.
        double maxWidth = Math.Max(ColumnWidth, Math.Max(roomX.Left, roomX.Right) - ScreenMargin - Chrome);
        var (perColumn, scrolls) = FitColumns(children.Count, room.Full - 2 * ScreenMargin, maxWidth);
        double height = Math.Min(children.Count, perColumn) * _itemHeight + ChromeHeight + (scrolls ? ScrollBarHeight : 0);

        CloseFrom(parent.Depth + 1);
        if (parent.Sub is not { } sub)
        {
            var newPresenter = new FlyoutPresenter
            {
                Style = PresenterStyle(),
                Shadow = new ThemeShadow(),
                Translation = new System.Numerics.Vector3(0, 0, 64), // Deeper than the menu's own.
                BorderThickness = new Thickness(1),
                // Flyouts get the overlay corner radius from the flyout system; a bare presenter
                // in a popup doesn't, so give it the same 8 px Windows 11 menus have.
                CornerRadius = new CornerRadius(8),
            };
            var newPopup = new Popup { Child = newPresenter, ShouldConstrainToRootBounds = false, IsLightDismissEnabled = false };
            parent.Host.Children.Add(newPopup);
            parent.Sub = sub = (newPopup, newPresenter);
        }
        var (popup, presenter) = sub;
        var host = new Grid();
        var level = new Level(parent.Depth + 1, host) { Popup = popup };
        host.Children.Add(BuildColumns(children, perColumn, scrolls, level));
        presenter.Content = host;
        presenter.MaxWidth = maxWidth;
        // A solid surface a shade darker than the menu, with a light edge: the translucent menu
        // material over the menu behind looks the same as that menu, and the apps behind would
        // show through as if they were in it.
        bool light = from.ActualTheme == ElementTheme.Light;
        presenter.Background = new SolidColorBrush(light
            ? Windows.UI.Color.FromArgb(0xFF, 0xE9, 0xE9, 0xE9)
            : Windows.UI.Color.FromArgb(0xFF, 0x1C, 0x1C, 0x1C));
        presenter.BorderBrush = new SolidColorBrush(light
            ? Windows.UI.Color.FromArgb(0x40, 0x00, 0x00, 0x00)
            : Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
        // Beside the folder, its first item level with it; up from it if it doesn't fit below,
        // else as low as the screen allows. (Offsets are from the parent menu's corner.)
        var at = from.TransformToVisual(parent.Host).TransformPoint(new Windows.Foundation.Point(0, 0));
        double y = height <= room.Below - ScreenMargin ? at.Y - Chrome
            : height <= room.Above - ScreenMargin ? at.Y + from.ActualHeight - height + Chrome
            : at.Y - (room.Full - room.Below) + ScreenMargin;
        popup.HorizontalOffset = at.X + from.ActualWidth + Chrome;
        popup.VerticalOffset = y;
        // No room on the right once it has a size: open on the left of the menu instead.
        // (The new content's size, as the reused presenter may keep its old one.)
        void FitSideways(object sender, SizeChangedEventArgs e)
        {
            host.SizeChanged -= FitSideways;
            double width = Math.Min(e.NewSize.Width + 2 * Chrome, maxWidth);
            if (width > roomX.Right - ScreenMargin && roomX.Left > roomX.Right)
                popup.HorizontalOffset = at.X - width;
        }
        host.SizeChanged += FitSideways;

        parent.OpenFrom = from;
        MarkOpen(from, true);
        _levels.Add(level);
        popup.IsOpen = true;
    }

    private void OnItemKeyDown(Button button, CascadeItem item, Level level, int columnIndex, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Right when item.IsFolder:
                Activate(button, item, level, focusFirst: true);
                e.Handled = true;
                break;
            case VirtualKey.Escape when level.Depth > 0:
                // Back to the folder this submenu came from.
                CloseToParent(level);
                e.Handled = true;
                break;
            case VirtualKey.Left when columnIndex == 0 && level.Depth > 0:
                CloseToParent(level);
                e.Handled = true;
                break;
            case VirtualKey.Left or VirtualKey.Right:
                // To the next column. (Left to XAML, a menu that scrolls sideways would only scroll.)
                FocusManager.TryMoveFocus(
                    e.Key == VirtualKey.Left ? FocusNavigationDirection.Left : FocusNavigationDirection.Right,
                    new FindNextElementOptions { SearchRoot = level.Host });
                e.Handled = true;
                break;
        }
    }

    /// <summary>Back to the folder this submenu came from.</summary>
    private void CloseToParent(Level level)
    {
        var owner = _levels[level.Depth - 1].OpenFrom;
        CloseFrom(level.Depth);
        owner?.Focus(FocusState.Keyboard);
    }

    private void FocusFirstIn(int depth)
    {
        if (depth >= _levels.Count)
            return;
        // Host > columns > first column > first item. It has to be in the tree to take focus.
        if (_levels[depth].Host.Children is not [Panel { Children: [Panel { Children: [Control first, ..] }, ..] }, ..])
            return;
        if (first.IsLoaded)
            first.Focus(FocusState.Keyboard);
        else
            first.Loaded += (_, _) => first.Focus(FocusState.Keyboard);
    }

    /// <summary>Closes the menus at <paramref name="depth"/> and deeper.</summary>
    private void CloseFrom(int depth)
    {
        for (int i = _levels.Count - 1; i >= depth; i--)
        {
            var level = _levels[i];
            _levels.RemoveAt(i);
            level.Hide();
        }
        if (depth > 0 && depth - 1 < _levels.Count)
        {
            MarkOpen(_levels[depth - 1].OpenFrom, false);
            _levels[depth - 1].OpenFrom = null;
        }
    }

    /// <summary>The folder whose submenu is open stays lit, as on Windows XP.</summary>
    private static void MarkOpen(Button? folder, bool open)
    {
        if (folder is null)
            return;
        if (!open)
        {
            folder.Background = new SolidColorBrush(Colors.Transparent);
            return;
        }
        var accent = new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
        accent.A = 0x55;
        folder.Background = new SolidColorBrush(accent);
    }

    private void OnLevelClosed(Level level)
    {
        // Light dismiss closed this one; take its submenus with it.
        int index = _levels.IndexOf(level);
        if (index >= 0)
            CloseFrom(index);
    }

    /// <summary>
    /// The columns decide the size, up to the width that each menu sets for itself; past that it
    /// scrolls sideways (the theme's own setting).
    /// </summary>
    private static Style PresenterStyle()
    {
        if (s_presenterStyle is not null)
            return s_presenterStyle;
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, double.PositiveInfinity));
        style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, double.PositiveInfinity));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4)));
        style.Setters.Add(new Setter(ScrollViewer.VerticalScrollModeProperty, ScrollMode.Disabled));
        style.Setters.Add(new Setter(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled));
        return s_presenterStyle = style;
    }
}
