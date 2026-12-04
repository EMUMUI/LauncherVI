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

    /// <summary>
    /// 工程引用的 WindowsAppSDK 1.8.260804001 要求的运行时下限；
    /// 低于它的包 WinAppSDK 的 bootstrapper 会直接拦下来。
    /// </summary>
    private static readonly Version RuntimeMinimumVersion = new(8000, 921, 1539, 0);
    /// <summary>
    /// 按 SDK 版本取（不是 /latest）：/latest 至今仍指向 1.8.260710，
    /// 它装的 Main / DDLM 只有 8000.921.1539.0，不够本工程需要的 8000.946.1701.0。
    /// </summary>
    private const string RuntimeDownloadUrl =
        "https://download.microsoft.com/download/712421b4-6f72-47fc-acb8-2ebf030b2260/WindowsAppRuntimeInstall-x64.exe";

    [STAThread]
    private static int Main(string[] args)
    {
#if !LAUNCHER_SELF_CONTAINED
        if (!HasWindowsAppRuntime(out string runtimeState))
        {
            return ReportMissingRuntime(runtimeState);
        }
#endif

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

    /// <summary>
    /// 当前机器上的 Windows App Runtime 1.8 够不够用。
    /// <para>
    /// 以前只比包名前缀，于是「装了个更旧的 1.8」会被判成就绪，启动器起来之后由 WinAppSDK
    /// 自己弹「Required components of the Windows App Runtime are missing」—— 那句话对用户
    /// 没有任何可操作信息。现在按版本比，并且要求三块同时在：框架包、DDLM、Main 包。
    /// </para>
    /// </summary>
    private static bool HasWindowsAppRuntime() => HasWindowsAppRuntime(out _);

    /// <summary>
    /// 顺带把「查到了什么」带出来：弹窗里直接显示。否则每次只收到一句「缺运行时」，
    /// 还得让用户翻日志才知道是框架旧、DDLM 旧，还是根本没装。
    /// </summary>
    private static bool HasWindowsAppRuntime(out string state)
    {
        try
        {
            bool framework = false, ddlm = false, main = false;
            var seen = new List<string>();
            var manager = new Windows.Management.Deployment.PackageManager();
            foreach (var package in manager.FindPackagesForUser(string.Empty))
            {
                string name = package.Id.Name;
                var id = package.Id.Version;
                var version = new Version(id.Major, id.Minor, id.Build, id.Revision);
                bool isFramework = name.StartsWith(RuntimePackagePrefix, StringComparison.OrdinalIgnoreCase);
                bool isDdlm = name.StartsWith("Microsoft.WinAppRuntime.DDLM.", StringComparison.OrdinalIgnoreCase);
                bool isMain = name.StartsWith("MicrosoftCorporationII.WinAppRuntime.Main.1.8", StringComparison.OrdinalIgnoreCase);
                if (!isFramework && !isDdlm && !isMain)
                    continue;

                seen.Add($"{(isFramework ? "framework" : isDdlm ? "ddlm" : "main")}={version}");
                if (version < RuntimeMinimumVersion)
                    continue;

                if (isFramework) framework = true;
                else if (isDdlm) ddlm = true;
                else main = true;
            }

            // Main 只用于部署/修复，bootstrapper 运行时并不需要它。把它算进门禁，
            // 会让「装了别的 1.8 版本 Main」的机器被误挡在门外。
            state = $"下限 {RuntimeMinimumVersion}；框架={framework} DDLM={ddlm} Main={main}；已见 [{string.Join(", ", seen)}]";
            return framework && ddlm;
        }
        catch (Exception)
        {
            // 查不出来就不拦：让它在正常的启动路径上报错，总比误报「缺运行时」好。
            state = "查询失败（不拦）";
            return true;
        }
    }

    /// <summary>缺运行时：问一句，愿意就打开下载页。</summary>
    private static int ReportMissingRuntime(string state)
    {
        const uint okCancel = 0x00000001 | 0x00000040;
        string logPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LauncherVI", "prereq.log");
        int answer = ShowMessage(
            $"启动器需要 Windows App Runtime 1.8（{RuntimeMinimumVersion} 或更高），这台机器上缺了或者版本太旧。\n\n" +
            $"本机检测：{state}\n\n" +
            "如果是从安装包装的，可以重新运行一次安装包，它会自动补齐；\n" +
            "也可以现在打开下载页手动安装，装完再启动一次。\n\n" +
            $"补装记录：{logPath}\n\n现在就打开下载页吗？",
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
