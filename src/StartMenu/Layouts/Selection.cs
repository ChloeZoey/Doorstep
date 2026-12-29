using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using Windows.UI.Core;
using Doorstep.Apps;
using Doorstep.Search;
using Doorstep.Storage;

namespace Doorstep.Layouts;

/// <summary>One thing that can be done to every selected item: a command, or a submenu of them.</summary>
internal sealed record BulkAction(string Text, string Glyph, Action? Run, IReadOnlyList<BulkAction>? Children = null)
{
    /// <summary>Shown checked, in a submenu (the selected tiles' current size).</summary>
    public bool IsChecked { get; init; }
}

/// <summary>
/// Picking several items in one list, for bulk changes (unpin, group, resize...). Ctrl+click or
/// Shift+click an item, or "Select" in its right-click menu, to start; the list then shows check
/// marks and a click picks instead of opening, until nothing is picked, Escape, or the menu hides.
/// One list at a time: starting in another list ends the selection in the first.
/// </summary>
internal sealed class Selection
{
    private readonly MenuContext _context;
    private ListViewBase? _list;
    private ListViewSelectionMode _modeBefore; // The list's own, given back at the end.
    private object? _selectedBefore;

    public Selection(MenuContext context) => _context = context;

    /// <summary>The selection started, ended, or changed.</summary>
    public event Action? Changed;

    public bool IsActive => _list is not null;
    public ListViewBase? List => _list;
    public IReadOnlyList<object> Items => _list?.SelectedItems.ToList() ?? [];

    /// <summary>
    /// What the layout adds for its own items (resize, for tiles), after the shared actions.
    /// Set by the layout; cleared when it's replaced.
    /// </summary>
    public Func<IReadOnlyList<object>, IEnumerable<BulkAction>>? LayoutActions { get; set; }

    /// <summary>
    /// For a list's ItemClick, first thing: true when Ctrl or Shift was held and the click picked
    /// the item instead of opening it.
    /// </summary>
    public bool HandleClick(object sender, ItemClickEventArgs e)
    {
        if (sender is not ListViewBase list || !(IsDown(VirtualKey.Control) || IsDown(VirtualKey.Shift)))
            return false;
        // Not until the list is done with this click: with Ctrl it would go on to toggle the item
        // in the mode that Begin sets, unpicking it.
        var item = e.ClickedItem;
        list.DispatcherQueue.TryEnqueue(() =>
        {
            if (_context.IsShown && list.Items.Contains(item))
                Begin(list, item);
        });
        return true;
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    /// <summary>Starts selecting in <paramref name="list"/> (if not already), with the item picked.</summary>
    public void Begin(ListViewBase list, object item)
    {
        if (_list != list)
            End();
        if (_list is null)
        {
            _list = list;
            _modeBefore = list.SelectionMode;
            _selectedBefore = list.SelectedItem;
            if (_selectedBefore is not null)
                list.SelectedItem = null; // The highlighted search result isn't one that was picked.
            // From here a click toggles the item (the list's own Multiple mode), and opens nothing.
            list.IsItemClickEnabled = false;
            list.SelectionMode = ListViewSelectionMode.Multiple;
            list.SelectionChanged += OnSelectionChanged;
        }
        if (!list.SelectedItems.Contains(item))
            list.SelectedItems.Add(item);
        Changed?.Invoke();
    }

    public void SelectAll() => _list?.SelectAll();

    public bool IsSelected(object item) => _list?.SelectedItems.Contains(item) == true;

    public void End()
    {
        if (_list is not { } list)
            return;
        _list = null;
        list.SelectionChanged -= OnSelectionChanged;
        list.SelectionMode = _modeBefore;
        if (_modeBefore == ListViewSelectionMode.Single)
            list.SelectedItem = _selectedBefore is { } item && list.Items.Contains(item) ? item : null;
        _selectedBefore = null;
        list.IsItemClickEnabled = true;
        Changed?.Invoke();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_list is { SelectedItems.Count: 0 })
            End();
        else
            Changed?.Invoke();
    }

    // ---------------------------------------------------------------------------------------------
    // What can be done to the selection
    // ---------------------------------------------------------------------------------------------

    public static AppEntry? AppOf(object item) => item switch
    {
        AppEntry a => a,
        Tile t => t.App,
        SearchResult { App: { } a } => a,
        ProgramRow { App: { } a } => a,
        _ => null,
    };

    private static string? PathOf(object item) => item switch
    {
        SearchResult { Kind: ResultKind.File or ResultKind.Folder, Path: { } p } => p,
        ProgramRow { Folder: { } f } => ProgramsTree.FolderPath(f.RelativePath),
        _ => AppOf(item) is { HasFileTarget: true } app ? app.Record.TargetPath : null,
    };

    /// <summary>The actions that apply to the selected items, in menu order.</summary>
    public List<BulkAction> Actions()
    {
        var items = Items;
        var state = _context.State;
        var apps = items.Select(AppOf).OfType<AppEntry>().Distinct().ToList();
        var plainApps = apps.Where(a => !a.IsFolder).ToList();
        var files = items.Where(i => AppOf(i) is null).ToList();
        var actions = new List<BulkAction>();

        if (plainApps.Count > 0 || files.OfType<SearchResult>().Any())
        {
            actions.Add(new BulkAction("Open", "", () =>
                _ = OpenAsync(plainApps, files.OfType<SearchResult>().ToList())));
        }

        var unpinned = plainApps.Where(a => !state.IsPinned(a)).ToList();
        if (unpinned.Count > 0)
            actions.Add(new BulkAction(unpinned.Count == plainApps.Count ? "Pin to Start" : $"Pin {unpinned.Count} to Start", "", () =>
            {
                End();
                foreach (var app in unpinned)
                    state.Pin(app);
            }));

        var pinned = apps.Where(state.IsPinned).ToList();
        string unpin = pinned.Count == apps.Count ? "Unpin from Start" : $"Unpin {pinned.Count} from Start";
        // Unpinning a folder takes its apps along: say so, as its own menu does.
        int folders = pinned.Count(a => a.IsFolder);
        if (folders > 0)
            unpin = folders < pinned.Count ? unpin + ", with folders' apps"
                : folders == 1 ? "Unpin folder and its apps" : "Unpin folders and their apps";
        if (pinned.Count > 0)
            actions.Add(new BulkAction(unpin, "", () =>
            {
                End();
                _context.Unpin(pinned);
            }));

        // Into one folder: an existing one if a folder is among them, else a new one in the
        // first app's place.
        var folder = apps.FirstOrDefault(a => a.IsFolder);
        var toGroup = plainApps.Where(a => folder is null || state.FolderOf(a) != folder.ParsingName).ToList();
        if (apps.Count(a => a.IsFolder) <= 1 && (folder is null ? toGroup.Count >= 2 : toGroup.Count >= 1))
            actions.Add(new BulkAction(folder is null ? "Group in a folder" : "Add to " + folder.Name, "", () =>
            {
                End();
                string? target = folder?.ParsingName;
                foreach (var app in toGroup)
                {
                    if (target is null)
                    {
                        // The first one: the next joins it in a new folder, in its place.
                        if (state.FolderOf(app) is not null)
                            state.RemoveFromFolder(app);
                        target = app.ParsingName;
                        continue;
                    }
                    state.GroupWith(target, app);
                    if (!StateStore.IsFolderId(target))
                        target = state.FolderOf(app) ?? target;
                }
            }));

        var inFolders = plainApps.Where(a => state.FolderOf(a) is not null).ToList();
        if (inFolders.Count > 0)
            actions.Add(new BulkAction("Remove from folder", "", () =>
            {
                End();
                foreach (var app in inFolders)
                    state.RemoveFromFolder(app);
            }));

        if (plainApps.Count > 0)
            actions.Add(new BulkAction("Hide from Start", "", () =>
            {
                End();
                _context.HideApps(plainApps);
            }));

        if (LayoutActions?.Invoke(items) is { } extra)
            actions.AddRange(extra);

        var paths = items.Select(PathOf).OfType<string>().Distinct().ToList();
        if (paths.Count > 0)
            actions.Add(new BulkAction(paths.Count == 1 ? "Copy as path" : "Copy as paths", "", () =>
            {
                MenuContext.Copy(string.Join(Environment.NewLine, paths.Select(p => $"\"{p}\"")));
                End();
            }));

        return actions;
    }

    private async Task OpenAsync(IReadOnlyList<AppEntry> apps, IReadOnlyList<SearchResult> files)
    {
        try
        {
            if (await _context.OpenAllAsync(apps, files))
                End(); // After a no, the items stay picked.
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Open selection", ex);
        }
    }

    /// <summary>The actions as a right-click menu, for a right-click on a selected item.</summary>
    public MenuFlyout Menu()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(new MenuFlyoutItem { Text = Items.Count + " selected", IsEnabled = false });
        foreach (var action in Actions())
            menu.Items.Add(MenuItemFor(action));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MenuContext.MenuItem("Select all", "", SelectAll));
        menu.Items.Add(MenuContext.MenuItem("Clear selection", "", End));
        return menu;
    }

    public static MenuFlyoutItemBase MenuItemFor(BulkAction action)
    {
        if (action.Children is { } children)
        {
            var sub = new MenuFlyoutSubItem { Text = action.Text, Icon = new FontIcon { Glyph = action.Glyph } };
            foreach (var child in children)
            {
                if (child.Run is null)
                    continue;
                var item = new ToggleMenuFlyoutItem { Text = child.Text, IsChecked = child.IsChecked };
                var run = child.Run;
                item.Click += (_, _) => run();
                sub.Items.Add(item);
            }
            return sub;
        }
        return MenuContext.MenuItem(action.Text, action.Glyph, MenuContext.AfterMenu(action.Run ?? (() => { })));
    }
}
