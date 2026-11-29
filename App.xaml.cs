using Microsoft.UI.Xaml;

namespace LauncherVI;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        bool isProtocol = LauncherProtocol.TryGetActivation(args.Arguments, Environment.GetCommandLineArgs(), out var activation);
        if (isProtocol && activation == LauncherProtocolActivation.Open && LauncherProtocol.TryReturnToRunningWindow())
        {
            Exit();
            return;
        }

        var window = new MainWindow();
        _window = window;
        string icon = System.IO.Path.Combine(AppContext.BaseDirectory, "assets", "launcher-vi.ico");
        if (System.IO.File.Exists(icon))
            window.AppWindow.SetIcon(icon);
        window.Activate();

        if (isProtocol)
            window.HandleProtocolActivation(activation);
    }
}
