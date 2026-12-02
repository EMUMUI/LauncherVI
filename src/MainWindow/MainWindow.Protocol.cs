using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LauncherVI;

public sealed partial class MainWindow
{
    /// <summary>
    /// 协议激活的接收端：本进程持有主窗口，所以由它监听命名管道，把第二个进程
    /// 送来的 account / open 激活切到现有窗口上，而不是让那个进程再开一个窗口。
    /// </summary>
    private void StartActivationListener()
    {
        _ = LauncherSingleInstance.RunServerAsync(DispatchProtocolActivation, _lifetime.Token);
    }

    private bool DispatchProtocolActivation(LauncherProtocolActivation activation)
    {
        if (_closed)
            return false;

        // 管道回调在后台线程，UI 操作必须回到 DispatcherQueue；返回 true 表示已排队，
        // 让客户端可以立刻退出。
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
            {
                if (_closed)
                    return;
                HandleProtocolActivation(activation);
                Activate();
            }))
            return false;
        return true;
    }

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
