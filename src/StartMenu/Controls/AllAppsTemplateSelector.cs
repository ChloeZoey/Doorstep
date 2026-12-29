using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Doorstep.Apps;

namespace Doorstep.Controls;

/// <summary>All apps list items: apps, folders, and apps shown inside an open folder.</summary>
public sealed partial class AllAppsTemplateSelector : DataTemplateSelector
{
    public DataTemplate? App { get; set; }
    public DataTemplate? Folder { get; set; }
    public DataTemplate? FolderApp { get; set; }

    internal HashSet<AppEntry> InFolder { get; set; } = [];

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        AppFolderItem => Folder,
        AppEntry app when InFolder.Contains(app) => FolderApp,
        _ => App,
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}