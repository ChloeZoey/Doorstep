using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Doorstep.Layouts;

/// <summary>Pieces shared by the layouts modeled on older Windows versions.</summary>
internal static class ClassicParts
{
    /// <summary>A flat, full-width button with an icon: a "place" link like Documents or Run.</summary>
    public static Button Link(TextBlock text, string glyph, Action action, double height = 34)
    {
        text.VerticalAlignment = VerticalAlignment.Center;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16 });
        content.Children.Add(text);
        var button = new Button
        {
            Content = content,
            MinHeight = height,
            Padding = new Thickness(10, 0, 10, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(button, text.Text);
        button.Click += (_, _) => action();
        return button;
    }

    public static Button Link(string text, string glyph, Action action, double height = 34) =>
        Link(new TextBlock { Text = text }, glyph, action, height);

    public static UIElement Divider() => new Microsoft.UI.Xaml.Shapes.Rectangle
    {
        Height = 1,
        Margin = new Thickness(10, 6, 10, 6),
        Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0x30, 0x80, 0x80, 0x80)),
    };

    /// <summary>Renames a link button made by <see cref="Link(TextBlock, string, Action, double)"/>.</summary>
    public static void Rename(TextBlock text, string name)
    {
        text.Text = name;
        if (text.Parent is FrameworkElement { Parent: Button link })
            AutomationProperties.SetName(link, name);
    }
}
