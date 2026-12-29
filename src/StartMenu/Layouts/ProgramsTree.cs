using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Doorstep.Apps;

namespace Doorstep.Layouts;

/// <summary>
/// One row of a classic "All Programs" tree: a folder or an app, indented by depth.
/// </summary>
public sealed partial class ProgramRow : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    internal void NotifyExpandedChanged() => PropertyChanged?.Invoke(this, new(nameof(AutomationName)));

    internal ProgramRow(string name, int depth, AppEntry? app, ProgramFolder? folder)
    {
        Name = name;
        Depth = depth;
        App = app;
        Folder = folder;
    }

    public string Name { get; }
    public int Depth { get; }
    internal AppEntry? App { get; }
    internal ProgramFolder? Folder { get; }

    public bool IsFolder => Folder is not null;
    public ImageSource? Icon => App?.Icon;
    public Thickness Indent => new(Depth * 20, 0, 0, 0);
    public Visibility IconVisibility => IsFolder ? Visibility.Collapsed : Visibility.Visible;
    public Visibility FolderVisibility => IsFolder ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Screen readers: "Accessories, folder, collapsed".</summary>
    public string AutomationName => IsFolder ? $"{Name}, folder, {(Folder!.Expanded ? "expanded" : "collapsed")}" : Name;

    public override string ToString() => AutomationName;
}

internal sealed class ProgramFolder(string name, string relativePath = "")
{
    public string Name { get; } = name;

    /// <summary>Its path below Start Menu\Programs, e.g. "Accessories\System Tools".</summary>
    public string RelativePath { get; } = relativePath;
    public SortedDictionary<string, ProgramFolder> Folders { get; } = new(StringComparer.CurrentCultureIgnoreCase);
    public List<AppEntry> Apps { get; } = [];
    public bool Expanded { get; set; }
}

/// <summary>
/// The Start menu's folder structure, as Windows XP and 7 showed it under All Programs. The app
/// list itself is flat, so each app is placed in the folder where its shortcut lives (all users'
/// and this user's Start Menu\Programs, merged). Apps without a shortcut there, like Store apps,
/// sit at the top level.
/// </summary>
internal sealed class ProgramsTree
{
    private ProgramFolder _root = new("");
    private bool _foldersFirst;
    private string? _lastFolder;

    /// <summary>The whole tree, for layouts that show it as menus instead of rows.</summary>
    internal ProgramFolder Root => _root;

    /// <summary>Rows currently visible, for a ListView. Expanding a folder inserts its rows.</summary>
    public ObservableCollection<ProgramRow> Rows { get; } = [];

    /// <summary>Shortcut name → folder path below Programs (e.g. "Accessories"). Read on a background thread.</summary>
    public static Dictionary<string, string> ReadShortcutFolders()
    {
        var map = new Dictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        ];
        foreach (string root in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                continue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(root, "*.*", new EnumerationOptions
                         {
                             RecurseSubdirectories = true,
                             IgnoreInaccessible = true,
                             AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                         }))
                {
                    string ext = Path.GetExtension(file);
                    if (!ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string folder = Path.GetRelativePath(root, Path.GetDirectoryName(file)!);
                    if (folder == "." || folder.StartsWith("Startup", StringComparison.OrdinalIgnoreCase))
                        continue;
                    map.TryAdd(Path.GetFileNameWithoutExtension(file), folder);
                }
            }
            catch (Exception ex)
            {
                Storage.ErrorLog.Write("Programs folders", ex);
            }
        }
        return map;
    }

    /// <summary>
    /// The folder on disk: this user's copy if there is one, else the one for all users. (The
    /// menu shows the two merged.)
    /// </summary>
    public static string FolderPath(string relativePath)
    {
        string user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), relativePath);
        return Directory.Exists(user)
            ? user
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), relativePath);
    }

    /// <summary>
    /// Rebuild from the app list, keeping which folders are open. <paramref name="pathOf"/> gives
    /// each app's folder ("" for the top; null leaves it out): see AppListing.TreePath.
    /// </summary>
    /// <param name="lastFolder">A top-level folder to put after the others (Windows 7's Tools).</param>
    public void Build(IEnumerable<AppEntry> apps, Func<AppEntry, string?> pathOf, bool foldersFirst = false,
        string? lastFolder = null)
    {
        _foldersFirst = foldersFirst;
        _lastFolder = lastFolder;
        var expanded = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        CollectExpanded(_root, "", expanded);

        var root = new ProgramFolder("");
        foreach (var app in apps)
        {
            var folder = root;
            if (pathOf(app) is not { } path)
                continue;
            {
                foreach (string part in path.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!folder.Folders.TryGetValue(part, out var child))
                        folder.Folders[part] = child = new ProgramFolder(part, Path.Combine(folder.RelativePath, part));
                    folder = child;
                }
            }
            folder.Apps.Add(app);
        }
        RestoreExpanded(root, "", expanded);
        _root = root;
        Refill();
    }

    public void CollapseAll()
    {
        bool any = false;
        void Collapse(ProgramFolder folder)
        {
            foreach (var child in folder.Folders.Values)
            {
                any |= child.Expanded;
                child.Expanded = false;
                Collapse(child);
            }
        }
        Collapse(_root);
        if (any)
            Refill();
    }

    /// <summary>
    /// Open or close a folder row in place, so the list keeps its scroll position. Returns the
    /// range of rows that were inserted (empty when closing).
    /// </summary>
    public (int Start, int Count) Toggle(ProgramRow row)
    {
        if (row.Folder is not { } folder)
            return (0, 0);
        int index = Rows.IndexOf(row);
        if (index < 0)
            return (0, 0);

        folder.Expanded = !folder.Expanded;
        row.NotifyExpandedChanged();
        if (folder.Expanded)
        {
            var children = new List<ProgramRow>();
            AddRows(folder, row.Depth + 1, children);
            for (int i = 0; i < children.Count; i++)
                Rows.Insert(index + 1 + i, children[i]);
            return (index + 1, children.Count);
        }
        while (index + 1 < Rows.Count && Rows[index + 1].Depth > row.Depth)
            Rows.RemoveAt(index + 1);
        return (0, 0);
    }

    private void Refill()
    {
        var rows = new List<ProgramRow>();
        AddRows(_root, 0, rows);
        Rows.Clear();
        foreach (var row in rows)
            Rows.Add(row);
    }

    // A folder's programs, then its folders (as in Windows 7), each alphabetical; or folders first.
    private void AddRows(ProgramFolder folder, int depth, List<ProgramRow> rows)
    {
        if (!_foldersFirst)
            AddApps(folder, depth, rows);
        var children = depth == 0 && _lastFolder is { } last
            ? folder.Folders.Values.OrderBy(c => string.Equals(c.Name, last, StringComparison.CurrentCultureIgnoreCase) ? 1 : 0)
            : (IEnumerable<ProgramFolder>)folder.Folders.Values;
        foreach (var child in children)
        {
            rows.Add(new ProgramRow(child.Name, depth, null, child));
            if (child.Expanded)
                AddRows(child, depth + 1, rows);
        }
        if (_foldersFirst)
            AddApps(folder, depth, rows);
    }

    private static void AddApps(ProgramFolder folder, int depth, List<ProgramRow> rows)
    {
        foreach (var app in folder.Apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
            rows.Add(new ProgramRow(app.Name, depth, app, null));
    }

    private static void CollectExpanded(ProgramFolder folder, string path, HashSet<string> expanded)
    {
        foreach (var child in folder.Folders.Values)
        {
            string childPath = path + "\\" + child.Name;
            if (child.Expanded)
                expanded.Add(childPath);
            CollectExpanded(child, childPath, expanded);
        }
    }

    private static void RestoreExpanded(ProgramFolder folder, string path, HashSet<string> expanded)
    {
        foreach (var child in folder.Folders.Values)
        {
            string childPath = path + "\\" + child.Name;
            child.Expanded = expanded.Contains(childPath);
            RestoreExpanded(child, childPath, expanded);
        }
    }
}
