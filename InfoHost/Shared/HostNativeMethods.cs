using System.Runtime.InteropServices;

namespace DeepSeekHarnessLauncher;

internal static class Constants
{
    internal const string Title = "Launcher VI";
}

internal static class NativeMethods
{
    internal const int GWL_STYLE = -16;
    internal const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    internal const int DWMWCP_ROUND = 2;
    internal const int DWMWA_BORDER_COLOR = 34;
    internal const long WS_POPUP = 0x80000000L;
    internal static readonly IntPtr HWND_TOPMOST = new(-1);
    internal const uint SWP_NOSIZE = 1;
    internal const uint SWP_NOMOVE = 2;
    internal const uint SWP_NOZORDER = 4;
    internal const uint SWP_NOACTIVATE = 16;
    internal const uint SWP_FRAMECHANGED = 32;
    internal const uint SWP_SHOWWINDOW = 64;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    internal static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    internal static extern IntPtr SetWindowLongPtr(IntPtr handle, int index, IntPtr value);
    [DllImport("user32.dll")]
    internal static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")]
    internal static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
}
