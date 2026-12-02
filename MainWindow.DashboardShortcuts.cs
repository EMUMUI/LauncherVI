using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace LauncherVI;

/// <summary>
/// Home-screen shortcut labels.
/// The home screen used to carry its own floating 存档 button under the archive cards.
/// That was a second entry next to the designed one (the settings 存档 category and its
/// left-rail pin), and it only became visible once the optional rail slid away, so it
/// read as a stray control appearing out of nowhere; it is gone. What remains here is
/// the accessible name for the rail's settings gear, which used to be a hard-coded
/// Simplified Chinese string in XAML.
/// </summary>
public sealed partial class MainWindow
{
    private void ApplyDashboardShortcutLocalization()
    {
        string settings = _text.Get("settings");
        SettingsRailButtonLabel.Text = settings;
        AutomationProperties.SetName(SettingsRailButton, settings);
        ToolTipService.SetToolTip(SettingsRailButton, settings);
    }
}
