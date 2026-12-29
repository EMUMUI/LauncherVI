using System.Diagnostics;
using System.IO;
using LauncherVI.Engine;

namespace LauncherVI;

internal static class CustomLaunch
{
    internal static (LaunchPlan Plan, GpuAdapter? Gpu, bool SyncMenu, bool MissingGame) Prepare(
        string path, UiSettings ui, LauncherSettings settings, string gameExe, bool isLarp, bool autoLmb)
    {
        var passThrough = ui.CustomRepositoryPassLaunchParams && settings.Params.OverrideGameSettings
            ? LauncherLaunch.BuildLocalPassThrough(settings.Params)
            : null;
        var (effectiveArgs, effectiveEnv) = LauncherLocalRepository.BuildEffectiveLaunch(
            path, ui.CustomRepositoryArguments, settings.GameDir, gameExe,
            ui.CustomRepositoryEnvironment, passThrough);
        var localPlan = new LaunchPlan
        {
            Exe = path,
            Workdir = Path.GetDirectoryName(path)!,
            Args = [.. effectiveArgs],
            Env = effectiveEnv,
        };
        var gpu = isLarp ? LauncherLarpLaunch.SelectGpu(LauncherGpuInventory.Detect()) : null;
        localPlan = LauncherLarpLaunch.Prepare(localPlan, gpu, gameExe, LauncherPaths.DataDir);
        return (localPlan, gpu, passThrough is not null,
            (isLarp && localPlan.Args.Count == 0) || (autoLmb && gameExe.Length == 0));
    }

    // powershell/cmd 按控制台代码页（中文机器 936）写错误，按 UTF-8 解会变乱码；其他端口（Rust 系）是 UTF-8，保持默认。
    internal static bool IsConsoleHost(string path) =>
        Path.GetFileNameWithoutExtension(path) is var name &&
        (name.Equals("powershell", StringComparison.OrdinalIgnoreCase) ||
         name.Equals("pwsh", StringComparison.OrdinalIgnoreCase) ||
         name.Equals("cmd", StringComparison.OrdinalIgnoreCase));

    internal static System.Text.Encoding? ConsoleOutputEncoding()
    {
        try
        {
            int codePage = GetOEMCP();
            if (codePage is <= 0 or 65001)
                return null;
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            return System.Text.Encoding.GetEncoding(codePage);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException
            or DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern int GetOEMCP();

    /// <summary>
    /// larp 包里的 bin/launch.ps1 只认包目录的 game-dir.txt（configure.cmd 生成）。
    /// 启动器本来就知道游戏目录，缺这个文件就替用户写一份，省得脚本直接 throw。
    /// </summary>
    internal static void EnsureScriptPackageGameDir(LaunchPlan plan, string gameDir)
    {
        string? script = plan.Args.FirstOrDefault(arg =>
            arg.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)
            || arg.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
            || arg.EndsWith(".bat", StringComparison.OrdinalIgnoreCase));
        if (script is null || !Path.IsPathFullyQualified(script))
            return;
        string? bin = Path.GetDirectoryName(script);
        if (bin is null || !string.Equals(Path.GetFileName(bin), "bin", StringComparison.OrdinalIgnoreCase))
            return;
        string? package = Path.GetDirectoryName(bin);
        if (package is null || !LauncherLarpLaunch.IsPackage(Path.Combine(bin, "larp.exe")))
            return;
        string target = Path.Combine(package, "game-dir.txt");
        if (gameDir.Length == 0 || !Directory.Exists(gameDir) || !File.Exists(Path.Combine(gameDir, "game_scarlett_master.exe")))
            return;
        if (File.Exists(target))
        {
            // 文件在但指向的目录没有游戏（比如换过游戏目录），按当前配置纠正，否则脚本会一直找不到游戏。
            string current = File.ReadLines(target).FirstOrDefault()?.Trim() ?? string.Empty;
            if (current.Length > 0 && File.Exists(Path.Combine(current, "game_scarlett_master.exe")))
                return;
        }
        try
        {
            File.WriteAllText(target, gameDir + Environment.NewLine, new System.Text.UTF8Encoding(false));
            LauncherLog.Write("repo", $"已补写 game-dir.txt：{target} → {gameDir}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Write("repo", $"补写 game-dir.txt 失败：{ex.Message}");
        }
    }

    // 两秒内退出就返回退出码，还在跑返回 null。
    internal static async Task<int?> ExitCodeSoonAsync(Process process, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await LauncherProcess.WaitForExitOffThreadAsync(process, cts.Token).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }
}
