using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Doorstep.Apps;

/// <summary>
/// A folder in the All apps list (Accessibility, as in Windows 11): opens in place to show its
/// apps below it. Not a pinned folder, which is an AppEntry.
/// </summary>
public sealed partial class AppFolderItem(string name, IReadOnlyList<AppEntry> apps) : INotifyPropertyChanged
{
    private ImageSource? _icon;
    private bool _expanded;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; } = name;
    public IReadOnlyList<AppEntry> Apps { get; } = apps;

    /// <summary>Its apps' icons in a grid (see FolderIcon); a plain folder glyph until made.</summary>
    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            Notify(nameof(Icon));
            Notify(nameof(GlyphVisibility));
        }
    }

    public Visibility GlyphVisibility => _icon is null ? Visibility.Visible : Visibility.Collapsed;

    public bool Expanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value)
                return;
            _expanded = value;
            Notify(nameof(Expanded));
            Notify(nameof(Chevron));
            Notify(nameof(AutomationName));
        }
    }

    public string Chevron => _expanded ? "" : "";

    /// <summary>Screen readers: "Accessibility, folder, collapsed".</summary>
    public string AutomationName => $"{Name}, folder, {(_expanded ? "expanded" : "collapsed")}";

    public override string ToString() => AutomationName;

    private void Notify(string name) => PropertyChanged?.Invoke(this, new(name));
}