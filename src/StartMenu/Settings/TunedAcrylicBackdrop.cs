using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Doorstep.Settings;

/// <summary>
/// Desktop acrylic with a selectable kind (Base / Thin) and optional tint override. The built-in
/// DesktopAcrylicBackdrop exposes neither.
/// </summary>
internal sealed partial class TunedAcrylicBackdrop(DesktopAcrylicKind kind, float? tintOpacity) : SystemBackdrop
{
    private DesktopAcrylicController? _controller;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(target, xamlRoot);
        _controller = new DesktopAcrylicController { Kind = kind };
        // Default configuration tracks the window's theme and activation state for us.
        var configuration = GetDefaultSystemBackdropConfiguration(target, xamlRoot);
        _controller.SetSystemBackdropConfiguration(configuration);
        if (tintOpacity is { } tint)
        {
            // With any of these set, the controller keeps the rest of the light theme's colors
            // whatever the theme is. So all of them are set here, to Windows' own for each theme;
            // the menu makes a new backdrop when the theme changes.
            bool dark = configuration.Theme == SystemBackdropTheme.Dark, thin = kind == DesktopAcrylicKind.Thin;
            (_controller.TintColor, _controller.FallbackColor) = (dark, thin) switch
            {
                (true, false) => (Gray(0x20), Gray(0x1C)),
                (true, true) => (Gray(0x54), Gray(0x54)),
                (false, false) => (Gray(0xF3), Gray(0xEE)),
                (false, true) => (Gray(0xD3), Gray(0xD3)),
            };
            _controller.TintOpacity = tint;
            // Luminosity follows tint so low values actually read as more see-through.
            _controller.LuminosityOpacity = Math.Clamp(tint + 0.1f, 0f, 1f);
        }
        _controller.AddSystemBackdropTarget(target);
    }

    /// <summary>
    /// Nothing to do: the configuration in use updates itself. (Without this, the base class throws
    /// each time the theme changes.)
    /// </summary>
    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
    }

    private static Windows.UI.Color Gray(byte level) => Windows.UI.Color.FromArgb(0xFF, level, level, level);

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        base.OnTargetDisconnected(target);
        if (_controller is not null)
        {
            _controller.RemoveSystemBackdropTarget(target);
            _controller.Dispose();
            _controller = null;
        }
    }
}
