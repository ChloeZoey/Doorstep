using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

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
        // Without this, screen readers announce the toggles and combo boxes with no name, and
        // buttons without what they're for ("Reset").
        if (string.IsNullOrEmpty(AutomationProperties.GetName(control)))
            AutomationProperties.SetName(control, control is Button { Content: string text } && text != title ? $"{text}, {title}" : title);
        if (description is not null)
            AutomationProperties.SetHelpText(control, description);
        ControlHost.Content = control;
        if (control is Control c)
            c.IsEnabled = c.IsEnabled && enabled;
        if (!enabled)
            TextPanel.Opacity = 0.5;
    }

    public string Title => TitleText.Text;

    /// <summary>Puts the keyboard focus on the card's control (the first one that takes it). False if none does.</summary>
    public bool FocusControl(FocusState state) =>
        FocusManager.FindFirstFocusableElement(ControlHost) is Control control && control.Focus(state);
}
