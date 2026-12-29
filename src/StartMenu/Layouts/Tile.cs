using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Doorstep.Apps;

namespace Doorstep.Layouts;

/// <summary>
/// A pinned app or folder as a Windows 10 style tile: Small 1×1, Medium 2×2, Wide 4×2, Large 4×4
/// cells, drawn at a spot the layout works out (see <see cref="TileBoard"/>).
/// </summary>
public sealed partial class Tile
{
    public const double Cell = 52; // A small tile plus its 2 px margin on each side.

    internal Tile(AppEntry app, string size, bool accent, string? inFolder = null)
    {
        App = app;
        Size = size;
        InFolder = inFolder;
        (Columns, Rows) = TileBoard.SizeOf(size);
        Theme = accent ? ElementTheme.Dark : ElementTheme.Default;
        AccentVisibility = accent ? Visibility.Visible : Visibility.Collapsed;
        if (app.FolderApps is { } apps)
        {
            // Windows 10 showed a folder's apps as a grid of little icons on the tile.
            var (columns, rows, cell, icon) = size switch
            {
                "Small" => (2, 2, 20.0, 16.0),
                "Wide" => (6, 3, 22.0, 18.0),
                "Large" => (6, 6, 30.0, 26.0),
                _ => (3, 3, 22.0, 18.0),
            };
            FolderIcons = apps.Take(columns * rows).Select(a => new FolderMini(a.Icon, cell, icon)).ToList();
            FolderGridWidth = columns * cell;
        }
    }

    public AppEntry App { get; }
    public string Size { get; }
    public string Name => App.Name;
    public ImageSource? Icon => IconSize > 32 ? App.IconAt(IconSize) : App.Icon; // (Icon is decoded at 32 px.)
    public int Columns { get; }
    public int Rows { get; }

    /// <summary>The folder (by id) this tile shows inside of, when it's open.</summary>
    internal string? InFolder { get; }

    /// <summary>Where it sits on the board, in pixels (its cell's corner; the tile has a 2 px margin).</summary>
    public double X { get; set; }
    public double Y { get; set; }

    public double PixelWidth => Columns * Cell - 4;
    public double PixelHeight => Rows * Cell - 4;

    public double IconSize => Size switch { "Small" => 24, "Large" => 64, _ => 40 };
    public Visibility NameVisibility => Size == "Small" ? Visibility.Collapsed : Visibility.Visible;
    public ElementTheme Theme { get; }
    public Visibility AccentVisibility { get; }

    public bool IsFolder => App.IsFolder;
    public Visibility IconVisibility => IsFolder ? Visibility.Collapsed : Visibility.Visible;
    public Visibility FolderVisibility => IsFolder ? Visibility.Visible : Visibility.Collapsed;
    public List<FolderMini> FolderIcons { get; } = [];
    public double FolderGridWidth { get; }

    /// <summary>The little icons sit a bit above the middle, clear of the name.</summary>
    public Thickness FolderGridMargin => Size == "Small" ? new Thickness(0) : new Thickness(0, 0, 0, 18);

    /// <summary>Grid items take their screen reader name from this.</summary>
    public override string ToString() => IsFolder ? $"{Name}, folder" : Name;
}

/// <summary>One of the little icons on a folder tile.</summary>
public sealed partial class FolderMini(ImageSource? icon, double cell, double size)
{
    public ImageSource? Icon { get; } = icon;
    public double Cell { get; } = cell;
    public double Size { get; } = size;
}

/// <summary>A GridView whose items sit where their tile says, on a Canvas panel.</summary>
public sealed partial class TileGridView : GridView
{
    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        if (item is Tile tile && element is UIElement container)
        {
            Canvas.SetLeft(container, tile.X);
            Canvas.SetTop(container, tile.Y);
        }
    }
}
