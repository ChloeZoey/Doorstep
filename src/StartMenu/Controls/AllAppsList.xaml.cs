using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Doorstep.Apps;
using Doorstep.Layouts;

namespace Doorstep.Controls;

public sealed partial class AllAppsList : UserControl
{
    private MenuContext? _context;
    private bool _dragAttached;

    /// <summary>
    /// The app names' text size, where a layout wants it other than the usual. The rows set
    /// their own size, so it goes on each row as it's made (a row style of our own would
    /// replace the theme's rather than add to it).
    /// </summary>
    public double ItemFontSize
    {
        set
        {
            if (_itemFontSize is null)
                List.ContainerContentChanging += (_, e) =>
                {
                    if (_itemFontSize is { } size)
                        e.ItemContainer.FontSize = size;
                };
            _itemFontSize = value;
        }
    }

    private double? _itemFontSize;

    public AllAppsList()
    {
        InitializeComponent();
    }

    internal void Attach(MenuContext context)
    {
        _context = context;
        if (!_dragAttached)
        {
            _dragAttached = true;
            context.AttachDrag(List);
        }
        context.AppsChanged += Refresh;
        Refresh();
    }

    internal void Detach()
    {
        if (_context is not null)
            _context.AppsChanged -= Refresh;
        _context = null;
    }

    private List<AppGroup> _groups = [];

    // Apps showing inside an open folder (drawn indented).
    private readonly HashSet<AppEntry> _inFolder = [];

    private void Refresh()
    {
        if (_context is null)
            return;
        _groups = _context.AppGroups();
        _inFolder.Clear();
        foreach (var group in _groups)
        {
            foreach (var folder in group.OfType<AppFolderItem>().Where(f => f.Expanded).ToList())
                InsertApps(group, folder);
        }
        if (List.ItemTemplateSelector is AllAppsTemplateSelector selector)
            selector.InFolder = _inFolder;
        Source.Source = _groups;
        List.ItemsSource = Source.View;
        LettersGrid.ItemsSource = Source.View.CollectionGroups;
    }

    /// <summary>Opens or closes a folder in place: its apps appear below it.</summary>
    private void Toggle(AppFolderItem folder)
    {
        foreach (var group in _groups)
        {
            if (!group.Contains(folder))
                continue;
            if (folder.Expanded)
            {
                foreach (var app in folder.Apps)
                {
                    group.Remove(app);
                    _inFolder.Remove(app);
                }
                folder.Expanded = false;
            }
            else
            {
                folder.Expanded = true;
                InsertApps(group, folder);
                List.ScrollIntoView(folder.Apps[^1]);
            }
            return;
        }
    }

    private void InsertApps(AppGroup group, AppFolderItem folder)
    {
        int index = group.IndexOf(folder);
        for (int i = 0; i < folder.Apps.Count; i++)
        {
            _inFolder.Add(folder.Apps[i]);
            group.Insert(index + 1 + i, folder.Apps[i]);
        }
    }

    /// <summary>Back to the top, letters closed, folders closed (on hide).</summary>
    internal void Reset()
    {
        foreach (var folder in _groups.SelectMany(g => g.OfType<AppFolderItem>()).Where(f => f.Expanded).ToList())
            Toggle(folder);
        if (!Zoom.IsZoomedInViewActive)
            Zoom.IsZoomedInViewActive = true;
        if (List.Items.Count > 0)
            List.ScrollIntoView(List.Items[0]);
    }

    internal bool FocusFirst() => List.ContainerFromIndex(0) is Control first && first.Focus(FocusState.Keyboard);

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (_context?.Selection.HandleClick(sender, e) == true)
            return;
        if (e.ClickedItem is AppEntry app)
            _context?.LaunchApp(app);
        else if (e.ClickedItem is AppFolderItem folder)
            Toggle(folder);
    }


    private void OnContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs e) =>
        _context?.OnAppContextRequested(e, inPinned: false);
}
