using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Doorstep.Native;
using Doorstep.Settings;

namespace Doorstep;

/// <summary>
/// Resizing by dragging the menu's edges. Only the edges away from where the menu is fixed can be
/// dragged: with a bottom taskbar and a left-aligned menu, that's the top and right. A centered
/// menu grows on both sides at once, so it stays centered.
/// </summary>
public sealed partial class StartWindow
{
    [Flags]
    private enum Sides { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

    private const double GripThickness = 6;
    private const double CornerSize = 14;

    private readonly List<ResizeGrip> _grips = [];
    private MenuSize? _resizeSize;
    private ResizeGrip? _activeGrip;
    private Windows.Graphics.PointInt32 _resizeStartCursor;
    private MenuSize _resizeStartSize = new();

    private void CreateResizeGrips()
    {
        AddGrip(Sides.Left, InputSystemCursorShape.SizeWestEast);
        AddGrip(Sides.Right, InputSystemCursorShape.SizeWestEast);
        AddGrip(Sides.Top, InputSystemCursorShape.SizeNorthSouth);
        AddGrip(Sides.Bottom, InputSystemCursorShape.SizeNorthSouth);
        AddGrip(Sides.Top | Sides.Left, InputSystemCursorShape.SizeNorthwestSoutheast);
        AddGrip(Sides.Bottom | Sides.Right, InputSystemCursorShape.SizeNorthwestSoutheast);
        AddGrip(Sides.Top | Sides.Right, InputSystemCursorShape.SizeNortheastSouthwest);
        AddGrip(Sides.Bottom | Sides.Left, InputSystemCursorShape.SizeNortheastSouthwest);
    }

    private void AddGrip(Sides sides, InputSystemCursorShape cursor)
    {
        bool corner = sides is not (Sides.Left or Sides.Right or Sides.Top or Sides.Bottom);
        var grip = new ResizeGrip(sides, cursor)
        {
            HorizontalAlignment = sides.HasFlag(Sides.Left) ? HorizontalAlignment.Left
                : sides.HasFlag(Sides.Right) ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            VerticalAlignment = sides.HasFlag(Sides.Top) ? VerticalAlignment.Top
                : sides.HasFlag(Sides.Bottom) ? VerticalAlignment.Bottom : VerticalAlignment.Stretch,
            Visibility = Visibility.Collapsed,
        };
        if (corner)
        {
            grip.Width = CornerSize;
            grip.Height = CornerSize;
        }
        else if (sides is Sides.Left or Sides.Right)
        {
            grip.Width = GripThickness;
        }
        else
        {
            grip.Height = GripThickness;
        }
        grip.PointerPressed += OnGripPressed;
        grip.PointerMoved += OnGripMoved;
        grip.PointerReleased += OnGripReleased;
        grip.PointerCaptureLost += OnGripCaptureLost;
        _grips.Add(grip);
        RootGrid.Children.Add(grip); // Last, so above the layout.
    }

    /// <summary>Show the grips for the sides that can move, given where the menu is fixed.</summary>
    private void UpdateResizeGrips()
    {
        Sides free = Sides.None;
        if (_fullScreen)
        {
            foreach (var grip in _grips)
                grip.Visibility = Visibility.Collapsed;
            return;
        }
        if (_anchorX != Anchor.Start) free |= Sides.Left;
        if (_anchorX != Anchor.End) free |= Sides.Right;
        if (_anchorY != Anchor.Start) free |= Sides.Top;
        if (_anchorY != Anchor.End) free |= Sides.Bottom;
        foreach (var grip in _grips)
            grip.Visibility = (grip.Sides & free) == grip.Sides ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnGripPressed(object sender, PointerRoutedEventArgs e)
    {
        var grip = (ResizeGrip)sender;
        if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed || !grip.CapturePointer(e.Pointer))
            return;
        _activeGrip = grip;
        Win32.GetCursorPos(out _resizeStartCursor);
        // From the size on screen: the saved one can be bigger than this screen has room for.
        var display = _display ?? DisplayArea.Primary;
        var size = ScaledSize(display);
        double scale = ScaleFor(display);
        _resizeStartSize = new MenuSize { Width = size.Width / scale, Height = size.Height / scale };
        e.Handled = true;
    }

    private void OnGripMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_activeGrip is null || !ReferenceEquals(sender, _activeGrip))
            return;
        Win32.GetCursorPos(out var cursor);
        double scale = Win32.GetDpiForWindow(_hwnd) / 96.0;
        double dx = (cursor.X - _resizeStartCursor.X) / scale;
        double dy = (cursor.Y - _resizeStartCursor.Y) / scale;
        if (dx == 0 && dy == 0 && _resizeSize is null)
            return; // Only a click so far.

        // A centered side grows on both sides, so it takes twice the pointer's movement.
        double xFactor = _anchorX == Anchor.Center ? 2 : 1;
        double yFactor = _anchorY == Anchor.Center ? 2 : 1;
        var sides = _activeGrip.Sides;
        double width = _resizeStartSize.Width;
        double height = _resizeStartSize.Height;
        if (sides.HasFlag(Sides.Right)) width += dx * xFactor;
        if (sides.HasFlag(Sides.Left)) width -= dx * xFactor;
        if (sides.HasFlag(Sides.Bottom)) height += dy * yFactor;
        if (sides.HasFlag(Sides.Top)) height -= dy * yFactor;

        // No bigger than the screen has room for, and within the settings' limits. The side that
        // isn't dragged keeps its saved size, even one too big for this screen.
        var work = TaskbarOn(_display ?? DisplayArea.Primary).Area;
        double maxWidth = Math.Min(LayoutSettings.MaxWidth, work.Width / scale);
        double maxHeight = Math.Min(LayoutSettings.MaxHeight, work.Height / scale);
        var saved = S.Layout.SizeFor(S.Layout.Style);
        _resizeSize = new MenuSize
        {
            Width = (sides & (Sides.Left | Sides.Right)) == 0 ? saved.Width
                : Math.Round(Math.Clamp(width, LayoutSettings.MinWidth, Math.Max(LayoutSettings.MinWidth, maxWidth))),
            Height = (sides & (Sides.Top | Sides.Bottom)) == 0 ? saved.Height
                : Math.Round(Math.Clamp(height, LayoutSettings.MinHeight, Math.Max(LayoutSettings.MinHeight, maxHeight))),
        };
        AppWindow.MoveAndResize(ComputeBounds(null, keepDisplay: true));
        e.Handled = true;
    }

    private void OnGripReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_activeGrip is not null)
            _activeGrip.ReleasePointerCapture(e.Pointer);
        EndResize();
        e.Handled = true;
    }

    private void OnGripCaptureLost(object sender, PointerRoutedEventArgs e) => EndResize();

    /// <summary>Keep the new size: it's saved for this menu style.</summary>
    private void EndResize()
    {
        if (_activeGrip is null)
            return;
        _activeGrip = null;
        if (_resizeSize is { } size)
        {
            _resizeSize = null;
            _settings.Update(x => x.Layout.SetSize(x.Layout.Style, size.Width, size.Height), this);
        }
    }

    /// <summary>A transparent strip along an edge that shows a resize cursor.</summary>
    private sealed partial class ResizeGrip : Grid
    {
        public ResizeGrip(Sides sides, InputSystemCursorShape cursor)
        {
            Sides = sides;
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            ProtectedCursor = InputSystemCursor.Create(cursor);
        }

        public Sides Sides { get; }
    }
}
