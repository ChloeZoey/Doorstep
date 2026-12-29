using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;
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
        var groups = _context.AppGroups();
        var wasInFolder = _inFolder.ToHashSet();
        _inFolder.Clear();
        foreach (var group in groups)
        {
            foreach (var folder in group.OfType<AppFolderItem>().Where(f => f.Expanded).ToList())
                InsertApps(group, folder);
        }
        if (List.ItemTemplateSelector is AllAppsTemplateSelector selector)
            selector.InFolder = _inFolder;

        // Mostly it's one app more or less under the same letters: change just that, and the list
        // stays where it is.
        if (groups.Select(g => g.Title).SequenceEqual(_groups.Select(g => g.Title)))
        {
            for (int i = 0; i < groups.Count; i++)
            {
                // Into or out of a folder, an app is drawn differently: a new row.
                foreach (var app in _groups[i].OfType<AppEntry>().Where(a => wasInFolder.Contains(a) != _inFolder.Contains(a)).ToList())
                    _groups[i].Remove(app);
                MenuContext.Sync(_groups[i], groups[i]);
            }
            return;
        }

        // A letter came or went: a new source. That starts at its top without the focus, so go
        // back to where the list was.
        int top = _panel?.FirstVisibleIndex ?? 0, focused = FocusedIndex();
        _groups = groups;
        Source.Source = _groups;
        List.ItemsSource = Source.View;
        LettersGrid.ItemsSource = Source.View.CollectionGroups;
        if (top > 0 && List.Items.Count > 0)
            List.ScrollIntoView(List.Items[Math.Min(top, List.Items.Count - 1)], ScrollIntoViewAlignment.Leading);
        if (focused >= 0)
            FocusItem(Math.Min(focused, List.Items.Count - 1), FocusState.Programmatic);
    }

    private ItemsStackPanel? _panel;

    private void OnPanelLoaded(object sender, RoutedEventArgs e) => _panel = sender as ItemsStackPanel;

    /// <summary>The row with the keyboard focus, -1 if that's elsewhere.</summary>
    private int FocusedIndex() =>
        _context?.IsShown == true && XamlRoot is { } root && FocusManager.GetFocusedElement(root) is SelectorItem item
            ? List.IndexFromContainer(item) : -1;

    private bool FocusItem(int index, FocusState state)
    {
        if (index < 0 || index >= List.Items.Count)
            return false;
        List.ScrollIntoView(List.Items[index]);
        List.UpdateLayout(); // Scrolled away, it had no row to focus.
        return List.ContainerFromIndex(index) is Control row && row.Focus(state);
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
                // All of its apps in view, or from the first one if they don't fit.
                List.ScrollIntoView(folder.Apps[^1]);
                List.UpdateLayout();
                List.ScrollIntoView(folder);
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

    internal bool FocusFirst() => FocusItem(0, FocusState.Keyboard);

    /// <summary>Escape among the letters goes back to the list, instead of closing the menu.</summary>
    private void OnZoomKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || Zoom.IsZoomedInViewActive)
            return;
        e.Handled = true;
        Zoom.IsZoomedInViewActive = true;
        DispatcherQueue.TryEnqueue(() => List.Focus(FocusState.Keyboard)); // Once it's in view.
    }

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
