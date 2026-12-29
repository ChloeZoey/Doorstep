using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Doorstep.Settings;

namespace Doorstep.Layouts;

/// <summary>A redesigned Windows 11 menu. Skeleton until the design is settled.</summary>
public sealed partial class ReimaginedLayout : UserControl, IStartLayout
{
    private readonly MenuContext _context;
    private readonly SearchController _search;

    internal ReimaginedLayout(MenuContext context)
    {
        _context = context;
        InitializeComponent();
        AllApps.Attach(context);
        Footer.Attach(context);
        _search = new SearchController(context, SearchBoxElement, SearchView);
        _search.ActiveChanged += OnSearchActiveChanged;
        context.AppsChanged += _search.Refresh;
    }

    public FrameworkElement View => this;
    public TextBox SearchBox => SearchBoxElement;

    public void Detach()
    {
        _context.AppsChanged -= _search.Refresh;
        AllApps.Detach();
        Footer.Detach();
        _search.Reset();
    }

    public void OnShowing() => SearchBoxElement.Focus(FocusState.Programmatic);

    public void Reset(StartPage startPage)
    {
        _search.Reset();
        AllApps.Reset();
    }

    public bool HandleEscape() => false;

    public void SetStatus(string text) => Footer.SetStatus(text);

    public void ApplySettings()
    {
        Footer.ApplySettings();
        _search.Refresh();
    }

    private void OnSearchActiveChanged(bool active)
    {
        SearchView.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        AllApps.Visibility = ListHeader.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnSearchPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_search.IsActive)
        {
            bool elevate = Windows11Layout.IsDown(VirtualKey.Control) && Windows11Layout.IsDown(VirtualKey.Shift);
            e.Handled = _search.HandleKey(e.Key, elevate);
        }
        else if (e.Key == VirtualKey.Down)
        {
            e.Handled = AllApps.FocusFirst();
        }
    }
}
