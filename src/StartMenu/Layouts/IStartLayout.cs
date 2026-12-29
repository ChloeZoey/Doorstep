using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Doorstep.Settings;

namespace Doorstep.Layouts;

/// <summary>
/// A Start menu design. The window (StartWindow) owns everything layouts share: backdrop, theme,
/// placement, opening and closing, the entrance animation and keyboard routing. A layout draws
/// the inside, using MenuContext for data and actions, and the shared pieces in Controls/
/// (search results, all-apps list, footer) where they fit.
/// </summary>
internal interface IStartLayout
{
    /// <summary>The layout's root element; the window hosts it.</summary>
    FrameworkElement View { get; }

    /// <summary>Where typing goes. Null for a layout without a search box.</summary>
    TextBox? SearchBox { get; }

    /// <summary>
    /// Controls along the bottom that the undo bar has to stay above. Null if it fits between them.
    /// </summary>
    FrameworkElement? BottomControls => null;

    /// <summary>The menu is about to show: put focus where typing should go.</summary>
    void OnShowing();

    /// <summary>The menu was hidden: go back to the opening view for next time.</summary>
    void Reset(StartPage startPage);

    /// <summary>Escape with an empty search box. Return true to stay open (e.g. leave a sub-view).</summary>
    bool HandleEscape();

    /// <summary>Settings changed (the window already applied its own parts).</summary>
    void ApplySettings();

    /// <summary>Diagnostics or errors for a status line, if the layout has one.</summary>
    void SetStatus(string text);

    /// <summary>Being replaced by another layout: stop listening to MenuContext events.</summary>
    void Detach();
}

internal static class StartLayouts
{
    public static IStartLayout Create(MenuStyle style, MenuContext context) => style switch
    {
        MenuStyle.Reimagined => new ReimaginedLayout(context),
        MenuStyle.Windows7 => new Windows7Layout(context),
        MenuStyle.WindowsXP => new WindowsXPLayout(context),
        MenuStyle.Windows10 => new Windows10Layout(context),
        MenuStyle.Plasma => new PlasmaLayout(context),
        MenuStyle.Launchpad => new LaunchpadLayout(context),
        _ => new Windows11Layout(context),
    };
}
