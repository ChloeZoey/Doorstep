using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Doorstep.Apps;

namespace Doorstep.Search;

public enum ResultKind { App, Setting, File, Folder, Calculator, Command, Web }

/// <summary>
/// One row in search results or one Recommended tile: an app, a settings page, a file, or an
/// action (calculator answer, command, web search). Immutable once shown.
/// </summary>
// partial: lets the WinRT source generator make it readable by XAML under NativeAOT.
public sealed partial class SearchResult
{
    private ImageSource? _icon;
    private bool _iconLoaded;

    public required ResultKind Kind { get; init; }
    public required string Title { get; init; }
    public string Subtitle { get; init; } = string.Empty;

    /// <summary>The app for <see cref="ResultKind.App"/>.</summary>
    internal AppEntry? App { get; init; }

    /// <summary>File or folder path, or the command line for <see cref="ResultKind.Command"/>.</summary>
    public string? Path { get; init; }

    /// <summary>ms-settings: or web URI.</summary>
    public string? Uri { get; init; }

    /// <summary>Calculator answer, copied with Enter.</summary>
    public string? Value { get; init; }

    /// <summary>Cached PNG of a file icon.</summary>
    public string? IconPath { get; init; }

    /// <summary>Shown when there's no image.</summary>
    public string Glyph { get; init; } = "";

    /// <summary>Another app's icon to borrow (settings pages use the Settings app's).</summary>
    internal AppEntry? IconFrom { get; init; }

    /// <summary>When the file was opened or the app installed, for sorting Recommended.</summary>
    public DateTime? Time { get; init; }

    public ImageSource? Icon
    {
        get
        {
            if (!_iconLoaded)
            {
                _iconLoaded = true;
                _icon = App?.Icon ?? IconFrom?.Icon ?? (IconPath is { } path
                    ? new BitmapImage(new Uri(path)) { DecodePixelWidth = 32, DecodePixelType = DecodePixelType.Logical }
                    : null);
            }
            return _icon;
        }
    }

    /// <summary>A copy with another subtitle. Keeps the loaded icon, so the image doesn't blink.</summary>
    internal SearchResult WithSubtitle(string subtitle) => new()
    {
        Kind = Kind,
        Title = Title,
        Subtitle = subtitle,
        App = App,
        Path = Path,
        Uri = Uri,
        Value = Value,
        IconPath = IconPath,
        Glyph = Glyph,
        IconFrom = IconFrom,
        Time = Time,
        _icon = _icon,
        _iconLoaded = _iconLoaded,
    };

    public Visibility ImageVisibility => Icon is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility GlyphVisibility => Icon is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SubtitleVisibility => Subtitle.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public string AutomationName => Subtitle.Length == 0 ? Title : $"{Title}, {Subtitle}";

    /// <summary>List items take their screen reader name from this.</summary>
    public override string ToString() => AutomationName;

    /// <summary>Identity for "keep the highlighted row" when results refresh.</summary>
    public string Key => $"{Kind}|{App?.ParsingName ?? Path ?? Uri ?? Title}";
}

/// <summary>A titled section of search results.</summary>
public sealed partial class SearchGroup(string title, IEnumerable<SearchResult> items) : List<SearchResult>(items)
{
    public string Title { get; } = title;

    public override string ToString() => Title;
}
