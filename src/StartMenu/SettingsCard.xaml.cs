using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Doorstep;

public sealed partial class SettingsCard : UserControl
{
    /// <param name="imagePath">An image file to show in place of the glyph (an app's icon).</param>
    public SettingsCard(string title, string? description, string? glyph, FrameworkElement control, bool enabled,
        string? imagePath = null)
    {
        InitializeComponent();
        TitleText.Text = title;
        if (description is not null)
        {
            DescriptionText.Text = description;
            DescriptionText.Visibility = Visibility.Visible;
        }
        if (imagePath is not null && File.Exists(imagePath))
        {
            ImageElement.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(imagePath)) { DecodePixelWidth = 48 };
            ImageElement.Visibility = Visibility.Visible;
        }
        else if (glyph is not null)
        {
            IconElement.Glyph = glyph;
            IconElement.Visibility = Visibility.Visible;
        }
        // Without this, screen readers announce the toggles and combo boxes with no name.
        if (string.IsNullOrEmpty(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(control)))
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, title);
        ControlHost.Content = control;
        if (control is Control c)
            c.IsEnabled = c.IsEnabled && enabled;
        if (!enabled)
            TextPanel.Opacity = 0.5;
    }
}
