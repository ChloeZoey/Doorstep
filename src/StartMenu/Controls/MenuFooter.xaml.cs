using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Doorstep.Layouts;
using Doorstep.Settings;

namespace Doorstep.Controls;

public sealed partial class MenuFooter : UserControl
{
    private MenuContext? _context;
    private List<FooterFolder> _builtFolders = [];

    public MenuFooter()
    {
        InitializeComponent();
        Strip.SizeChanged += (_, _) => FitRow();
    }

    internal void Attach(MenuContext context)
    {
        _context = context;
        UserButton.Flyout = context.UserMenu();
        PowerButton.Flyout = context.PowerMenu();
        context.UserLoaded += ShowUser;
        ShowUser();
        ApplySettings();
    }

    internal void Detach()
    {
        if (_context is not null)
            _context.UserLoaded -= ShowUser;
        _context = null;
    }

    internal void SetStatus(string text) => StatusText.Text = text;

    /// <summary>No strip: just the controls, for a layout that puts them in its corners.</summary>
    internal void MakePlain(Thickness padding)
    {
        Strip.Background = null;
        Strip.BorderThickness = new Thickness(0);
        Strip.Padding = padding;
        FitRow();
    }

    /// <summary>A button beside the folder shortcuts, left of power.</summary>
    internal void AddButton(Button button)
    {
        Extras.Children.Add(button);
        FitRow();
    }

    /// <summary>
    /// Keeps the row inside the menu, however narrow: folder shortcuts that don't fit are left
    /// out, and the name gets what's left. The picture and Power always show.
    /// </summary>
    private void FitRow()
    {
        double width = Strip.ActualWidth - Strip.Padding.Left - Strip.Padding.Right;
        if (width <= 0)
            return;
        const double Picture = 56, NameGap = 12, ColumnGaps = 24, IconWidth = 44, Power = 48; // With the gaps between them.
        double room = width - Picture - ColumnGaps - Extras.Children.Count * IconWidth - Power;
        int fit = Math.Clamp((int)(room / IconWidth), 0, Folders.Children.Count);
        for (int i = 0; i < Folders.Children.Count; i++)
            Folders.Children[i].Visibility = i < fit ? Visibility.Visible : Visibility.Collapsed;
        room -= fit * IconWidth + NameGap;
        UserName.MaxWidth = Math.Max(0, room);
        // (Under a few letters' width, the name says nothing.)
        UserName.Visibility = _context?.S.Footer.ShowUserName == true && room >= 40 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A round icon button in the footer's style.</summary>
    internal static Button IconButton(string glyph, string name)
    {
        var button = new Button
        {
            Width = 40,
            Height = 40,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new FontIcon { Glyph = glyph, FontSize = 16 },
        };
        ToolTipService.SetToolTip(button, name);
        AutomationProperties.SetName(button, name);
        return button;
    }

    internal void ApplySettings()
    {
        if (_context is null)
            return;
        var footer = _context.S.Footer;
        UserName.Visibility = footer.ShowUserName ? Visibility.Visible : Visibility.Collapsed;
        if (!_builtFolders.SequenceEqual(footer.Folders))
            BuildFolders(footer.Folders);
        FitRow();
    }

    private void BuildFolders(List<FooterFolder> folders)
    {
        _builtFolders = [.. folders];
        Folders.Children.Clear();
        foreach (var folder in _builtFolders)
        {
            string name = MenuContext.FolderDisplayName(folder);
            var button = new Button
            {
                Width = 40,
                Height = 40,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Content = new FontIcon { Glyph = MenuContext.FolderGlyph(folder), FontSize = 16 },
            };
            ToolTipService.SetToolTip(button, name);
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => _context?.OpenFolder(folder);
            _context?.AttachFolder(button, MenuContext.FolderPath(folder));
            Folders.Children.Add(button);
        }
    }

    private void ShowUser()
    {
        if (_context?.User is not { } user)
            return;
        UserName.Text = user.DisplayName;
        UserPicture.DisplayName = user.DisplayName;
        AutomationProperties.SetName(UserButton, user.DisplayName);
        if (user.PicturePath is { } path && UserPicture.ProfilePicture is null)
            UserPicture.ProfilePicture = new BitmapImage(new Uri(path)) { DecodePixelWidth = 64 };
    }
}
