using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Doorstep.Apps;

/// <summary>Plain data as enumerated / persisted in the snapshot.</summary>
/// <param name="LargeIconPath">A bigger one, while a style that shows big icons is in use (AppCatalog.NeedIcons).</param>
public sealed record AppRecord(string Name, string ParsingName, string? Aumid, string? TargetPath, string? IconPath,
    string? LargeIconPath = null);

/// <summary>An app as shown in the UI. Instances are reused across rescans when unchanged.</summary>
public sealed partial class AppEntry : System.ComponentModel.INotifyPropertyChanged
{
    private ImageSource? _icon;
    private bool _hasRecentFiles;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Whether the app's jump list has recent files. Filled in by layouts that show it (Windows 7's
    /// arrows); false until checked.
    /// </summary>
    public bool HasRecentFiles
    {
        get => _hasRecentFiles;
        set
        {
            if (_hasRecentFiles == value)
                return;
            _hasRecentFiles = value;
            PropertyChanged?.Invoke(this, new(nameof(HasRecentFiles)));
            PropertyChanged?.Invoke(this, new(nameof(RecentFilesVisibility)));
        }
    }

    public Microsoft.UI.Xaml.Visibility RecentFilesVisibility =>
        _hasRecentFiles ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>When <see cref="HasRecentFiles"/> was last checked (Environment.TickCount64).</summary>
    internal long RecentFilesChecked { get; set; }

    public AppEntry(AppRecord record)
    {
        Record = record;
        SearchName = record.Name.ToLowerInvariant();
        Initials = BuildInitials(record.Name);
        TargetStem = string.IsNullOrEmpty(record.TargetPath)
            ? null
            : Path.GetFileNameWithoutExtension(record.TargetPath).ToLowerInvariant();
        if (TargetStem is "update" or "explorer" or "control")
            TargetStem = null;
        GroupKey = LetterIndex.Current.HeadingOf(record.Name);
    }

    /// <summary>A folder of pinned apps, shown among the pins like an app.</summary>
    internal AppEntry(AppRecord record, IReadOnlyList<AppEntry> folderApps) : this(record)
    {
        FolderApps = folderApps;
    }

    /// <summary>For a pinned folder: its apps. Null for an app.</summary>
    public IReadOnlyList<AppEntry>? FolderApps { get; }
    public bool IsFolder => FolderApps is not null;

    public AppRecord Record { get; }
    public string Name => Record.Name;

    /// <summary>List and grid items take their screen reader name from this.</summary>
    public override string ToString() => Name;
    public string ParsingName => Record.ParsingName;

    /// <summary>Packaged (MSIX/UWP) apps have an AUMID of the form Family!AppId.</summary>
    public bool IsPackaged => Record.Aumid?.Contains('!') == true;

    /// <summary>Win32 app whose target is an executable we can elevate or locate.</summary>
    public bool HasFileTarget =>
        !IsFolder && !IsPackaged && !string.IsNullOrEmpty(Record.TargetPath) && Path.IsPathFullyQualified(Record.TargetPath);

    // Precomputed for search.
    internal string SearchName { get; }
    internal string Initials { get; }

    /// <summary>
    /// The program's file name. Null for ones that only open something else, which say nothing about
    /// the app: Discord's Update.exe, or a shortcut that shows a folder in explorer.exe.
    /// </summary>
    internal string? TargetStem { get; }

    /// <summary>Its heading in an A-to-Z list.</summary>
    public string GroupKey { get; }

    public string Kind => IsFolder ? "Folder" : IsPackaged ? "App" : "Desktop app";

    /// <summary>Created lazily on the UI thread the first time a template binds to it.</summary>
    public ImageSource? Icon
    {
        get
        {
            // (The bigger file, where there is one, is for screens scaled over 200%.)
            if (_icon is null && (Record.LargeIconPath ?? Record.IconPath) is { } path)
            {
                _icon = new BitmapImage
                {
                    DecodePixelType = DecodePixelType.Logical,
                    DecodePixelWidth = 32,
                    DecodePixelHeight = 32,
                    UriSource = new Uri(path),
                };
            }
            return _icon;
        }
    }

    private (double Size, ImageSource Image)? _largeIcon;

    /// <summary>
    /// For icons over 32 px: from the bigger file where there is one, decoded at exactly the size
    /// it's shown at, so nothing scales it a second time. Keeps the last size asked for.
    /// </summary>
    internal ImageSource? IconAt(double size)
    {
        if (_largeIcon is { } last && last.Size == size)
            return last.Image;
        if ((Record.LargeIconPath ?? Record.IconPath) is not { } path)
            return null;
        var image = new BitmapImage
        {
            DecodePixelType = DecodePixelType.Logical,
            DecodePixelWidth = (int)Math.Round(size),
            DecodePixelHeight = (int)Math.Round(size),
            UriSource = new Uri(path),
        };
        _largeIcon = (size, image);
        return image;
    }

    /// <summary>The size of <see cref="LargeIcon"/>, which the style in use sets.</summary>
    internal static double LargeIconSize { get; set; } = 48;

    /// <summary>For templates with one size of big icon.</summary>
    public ImageSource? LargeIcon => IconAt(LargeIconSize);

    private static string BuildInitials(string name)
    {
        Span<char> buffer = stackalloc char[Math.Min(name.Length, 64)];
        int count = 0;
        bool atWordStart = true;
        foreach (char c in name)
        {
            if (count == buffer.Length)
                break;
            if (char.IsLetterOrDigit(c))
            {
                if (atWordStart || char.IsUpper(c))
                    buffer[count++] = char.ToLowerInvariant(c);
                atWordStart = false;
            }
            else
            {
                atWordStart = true;
            }
        }
        return new string(buffer[..count]);
    }
}

/// <summary>
/// An alphabetical group in All apps: apps and folders (AppFolderItem), and an open folder's apps
/// below it. The group is its own item list (no ItemsPath reflection).
/// </summary>
public sealed partial class AppGroup(string key, IEnumerable<object> items, string? title = null)
    : System.Collections.ObjectModel.ObservableCollection<object>(items)
{
    /// <summary>A letter, shown in the jump grid.</summary>
    public string Key { get; } = key;

    /// <summary>The header above the group in the list.</summary>
    public string Title { get; } = title ?? key;

    public override string ToString() => Title;
}
