using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Doorstep.Apps;

/// <summary>Plain data as enumerated / persisted in the snapshot.</summary>
public sealed record AppRecord(string Name, string ParsingName, string? Aumid, string? TargetPath, string? IconPath);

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
        GroupKey = BuildGroupKey(record.Name);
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
    internal string? TargetStem { get; }

    public string GroupKey { get; }

    public string Kind => IsFolder ? "Folder" : IsPackaged ? "App" : "Desktop app";

    /// <summary>Created lazily on the UI thread the first time a template binds to it.</summary>
    public ImageSource? Icon
    {
        get
        {
            if (_icon is null && Record.IconPath is { } path)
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

    private ImageSource? _largeIcon;

    /// <summary>For big icons (48 px and up): decoded from the same file, at full size.</summary>
    public ImageSource? LargeIcon
    {
        get
        {
            if (_largeIcon is null && Record.IconPath is { } path)
            {
                _largeIcon = new BitmapImage
                {
                    DecodePixelType = DecodePixelType.Physical,
                    DecodePixelWidth = 64,
                    DecodePixelHeight = 64,
                    UriSource = new Uri(path),
                };
            }
            return _largeIcon;
        }
    }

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

    internal static string BuildGroupKey(string name)
    {
        foreach (char c in name)
        {
            if (char.IsWhiteSpace(c))
                continue;
            char upper = char.ToUpperInvariant(RemoveDiacritic(c));
            return upper is >= 'A' and <= 'Z' ? upper.ToString() : "#";
        }
        return "#";
    }

    private static char RemoveDiacritic(char c)
    {
        if (c < 128)
            return c;
        string decomposed = c.ToString().Normalize(System.Text.NormalizationForm.FormD);
        return decomposed.Length > 0 ? decomposed[0] : c;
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
