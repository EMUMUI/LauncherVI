using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace LauncherVI;

/// <summary>
/// 自定义入口（<c>DISABLE_XAML_GENERATED_MAIN</c>）。
/// <para>
/// 启动器改成框架依赖之后，机器上必须装有 Windows App Runtime 1.8；缺了的话 WinUI 会在
/// 启动阶段直接崩，用户看不到任何有用信息。这里在碰任何 WinUI 类型之前先查一次，
/// 缺了就弹一个小窗，问要不要现在打开下载页。
/// </para>
/// </summary>
public static class Program
{
    private const string RuntimePackagePrefix = "Microsoft.WindowsAppRuntime.1.8";
    private const string RuntimeDownloadUrl =
        "https://aka.ms/windowsappsdk/1.8/latest/windowsappruntimeinstall-x64.exe";

    [STAThread]
    private static int Main(string[] args)
    {
        if (!HasWindowsAppRuntime())
        {
            return ReportMissingRuntime();
        }

        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(p =>
            {
                // WinUI 自动生成的 Main 会做这一步，手写入口必须自己补上：
                // 没有它，所有 await 续体都落在工作线程上，之后碰 XAML 就是
                // RPC_E_WRONG_THREAD（0x8001010E），界面会整片黑掉。
                var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                new App();
            });
            return 0;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ShowMessage($"启动器启动失败：{error.Message}\n\n若反复出现，可先安装/修复 Windows App Runtime 1.8。", "Launcher VI", 0x10);
            return 1;
        }
    }

    /// <summary>查一下当前用户是否装了 Windows App Runtime（按框架包名前缀匹配）。</summary>
    private static bool HasWindowsAppRuntime()
    {
        try
        {
            var manager = new Windows.Management.Deployment.PackageManager();
            foreach (var package in manager.FindPackagesForUser(string.Empty))
            {
                if (package.Id.Name.StartsWith(RuntimePackagePrefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
        catch (Exception)
        {
            // 查不出来就不拦：让它在正常的启动路径上报错，总比误报“缺运行时”好。
            return true;
        }
    }

    /// <summary>缺运行时：问一句，愿意就打开下载页。</summary>
    private static int ReportMissingRuntime()
    {
        const uint okCancel = 0x00000001 | 0x00000040;
        int answer = ShowMessage(
            "启动器需要 Windows App Runtime 1.8，这台机器上还没装。\n\n现在就打开下载页吗？（装完再启动一次即可）",
            "Launcher VI · 缺少运行时", okCancel);
        if (answer != 1)
            return 2;

        try
        {
            Process.Start(new ProcessStartInfo(RuntimeDownloadUrl) { UseShellExecute = true });
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ShowMessage($"打不开浏览器，请手动下载：\n{RuntimeDownloadUrl}", "Launcher VI", 0x40);
        }

        return 2;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);

    private static int ShowMessage(string text, string caption, uint type) =>
        MessageBox(IntPtr.Zero, text, caption, type);
}
