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
        if (tintOpacity is { } tint)
        {
            _controller.TintOpacity = tint;
            // Luminosity follows tint so low values actually read as more see-through.
            _controller.LuminosityOpacity = Math.Clamp(tint + 0.1f, 0f, 1f);
        }
        // Default configuration tracks the window's theme and activation state for us.
        _controller.SetSystemBackdropConfiguration(GetDefaultSystemBackdropConfiguration(target, xamlRoot));
        _controller.AddSystemBackdropTarget(target);
    }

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
