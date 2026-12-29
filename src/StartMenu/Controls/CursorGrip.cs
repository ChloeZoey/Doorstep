using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Doorstep.Controls;

/// <summary>A transparent strip that shows a resize cursor (ProtectedCursor needs a subclass).</summary>
public sealed partial class CursorGrip : Grid
{
    public CursorGrip(InputSystemCursorShape cursor)
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ProtectedCursor = InputSystemCursor.Create(cursor);
    }
}