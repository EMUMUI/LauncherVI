using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace LauncherVI;

public sealed partial class SettingsPane
{
    internal void CancelPendingConnectionProbe() => ConnectionSettingsControl.CancelPendingProbe();

    private void ApplyConnectionPalette()
    {
        ConnectionSettingsControl.ApplyPalette(
            (Brush)Resources["CardBrush"], (Brush)Resources["LineBrush"], (Brush)Resources["TextBrush"],
            (Brush)Resources["MutedBrush"], (Brush)Resources["AccentStrongBrush"], (Brush)Resources["AccentSoftBrush"]);
    }

    private Control[] ConnectionFocusStops() => ConnectionSettingsControl.FocusStops();
}
