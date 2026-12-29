using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Doorstep.Layouts;
using Doorstep.Search;

namespace Doorstep.Controls;

public sealed partial class SearchResultsView : UserControl
{
    private MenuContext? _context;

    public SearchResultsView()
    {
        InitializeComponent();
    }

    internal void Attach(MenuContext context)
    {
        if (_context is null)
            context.AttachDrag(List);
        _context = context;
    }

    internal ListView ResultsList => List;

    internal void Show(List<SearchGroup> groups, int selectedIndex, int count, string? emptyText)
    {
        Source.Source = groups;
        List.ItemsSource = Source.View;
        List.SelectedIndex = count > 0 ? selectedIndex : -1;
        NoResultsText.Text = emptyText ?? string.Empty;
        NoResultsText.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (_context?.Selection.HandleClick(sender, e) == true)
            return;
        if (e.ClickedItem is SearchResult result)
            _context?.Activate(result);
    }

    private void OnContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs e) =>
        _context?.OnResultContextRequested(e, inRecommended: false);
}
