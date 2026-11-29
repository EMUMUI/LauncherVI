using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LauncherVI;

internal enum LauncherProtocolActivation
{
    Open,
    Account
}

internal static class LauncherProtocol
{
    private const string Scheme = "ramirinkovi";
    internal const string ReturnLink = Scheme + "://";

    internal static bool TryReturnToRunningWindow()
    {
        if (Environment.ProcessPath is not { } executable)
            return false;

        using var current = Process.GetCurrentProcess();
        nint window = 0;
        DateTime latest = DateTime.MinValue;
        foreach (var candidate in Process.GetProcessesByName(current.ProcessName))
        {
            using (candidate)
            {
                try
                {
                    if (candidate.Id == current.Id || candidate.SessionId != current.SessionId)
                        continue;
                    nint handle = candidate.MainWindowHandle;
                    if (handle == 0 || !string.Equals(candidate.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var started = candidate.StartTime;
                    if (started <= latest)
                        continue;

                    latest = started;
                    window = handle;
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                {
                    // A window may have closed while we enumerated the launcher processes.
                }
            }
        }

        if (window == 0 || !IsWindow(window))
            return false;
        if (IsIconic(window))
            ShowWindowAsync(window, 9); // SW_RESTORE
        if (!SetForegroundWindow(window))
            FlashWindow(window, true);
        return true;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(nint window, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool invert);

    internal static bool TryGetActivation(string? launchArguments, string[] commandLineArguments,
        out LauncherProtocolActivation activation)
    {
        if (TryParse(launchArguments, out activation))
            return true;

        for (var index = 1; index < commandLineArguments.Length; index++)
            if (TryParse(commandLineArguments[index], out activation))
                return true;

        activation = default;
        return false;
    }

    private static bool TryParse(string? value, out LauncherProtocolActivation activation)
    {
        activation = default;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2048 ||
            !Uri.TryCreate(value.Trim().Trim('"'), UriKind.Absolute, out var uri) ||
            !uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase) ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0 || uri.Port != -1)
            return false;

        if (uri.Host.Length == 0 && uri.AbsolutePath == "/")
        {
            activation = LauncherProtocolActivation.Open;
            return true;
        }

        if (uri.AbsolutePath != "/")
            return false;

        if (uri.Host.Equals("open", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Equals("launcher", StringComparison.OrdinalIgnoreCase))
        {
            activation = LauncherProtocolActivation.Open;
            return true;
        }

        if (uri.Host.Equals("account", StringComparison.OrdinalIgnoreCase))
        {
            activation = LauncherProtocolActivation.Account;
            return true;
        }

        return false;
    }
}
