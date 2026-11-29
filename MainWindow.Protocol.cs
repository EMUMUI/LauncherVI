using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LauncherVI;

public sealed partial class MainWindow
{
    internal void HandleProtocolActivation(LauncherProtocolActivation activation)
    {
        _hasProtocolActivation = true;
        if (activation != LauncherProtocolActivation.Account)
            return;

        if (Root.IsLoaded)
        {
            OpenAccountSettings();
            return;
        }

        Root.Loaded += Root_LoadedForProtocol;
    }

    private void Root_LoadedForProtocol(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= Root_LoadedForProtocol;
        OpenAccountSettings();
    }

    private void OpenAccountSettings(Control? returnFocus = null)
    {
        if (_closed)
            return;

        SetMainInteractive(false);
        PreferencesPane.Open(returnFocus ?? SettingsButton, _reduceMotion, _text.Get);
        PreferencesPane.SelectAccountCategory();
    }
}
