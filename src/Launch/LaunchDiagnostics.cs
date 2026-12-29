using LauncherVI.Engine;

namespace LauncherVI;

internal sealed class LaunchDiagnostics
{
    private bool _launchDiagnosticsLogged;
    private bool _launchLogBroken;
    internal bool Broken => _launchLogBroken || LauncherLog.WriteBroken;

    /// <summary>
    /// 诊断信息（issue #39 建议 4 / #43 建议 6）：当前进程实际用着哪一套目录。
    /// 用户很容易把另一套数据目录里的版本当成「当前状态」，所以这三行必须在状态与日志里都出现。
    /// </summary>
    internal static string DescribeDiagnostics() =>
        $"数据根目录：{LauncherPaths.DataDir}\n"
        + $"配置文件：{LauncherPaths.SettingsFile}\n"
        + $"部署清单：{LauncherInstalledBuilds.StoreFile}";

    /// <summary>本次会话第一次算状态时做一次：日志写入自检 + 把诊断与完整性级别写进日志。</summary>
    internal void EnsureLaunchDiagnostics()
    {
        if (_launchDiagnosticsLogged)
            return;
        _launchDiagnosticsLogged = true;

        // 先自检：日志写不进去时，后面所有"失败要落盘"的话都无从谈起，界面必须知道这件事。
        _launchLogBroken = !LauncherLog.VerifyWritable("启动器启动");
        LauncherLog.Write("launch", $"{DescribeDiagnostics().Replace("\n", "；")}；{LauncherIntegrity.Describe()}");
        if (_launchLogBroken)
        {
            // 这条写不进日志也不奇怪 —— 所以它同时会在状态行里出现（ComposeLaunchStatus）。
            LauncherLog.Write("launch", $"日志写入失败：{LauncherLog.LastWriteFailure}");
        }
    }

    /// <summary>每次启动都把这套诊断写进任务日志：拉起端口之后回头翻，能确认是哪一套目录在跑。</summary>
    internal void Record(LauncherJob job, string repo, string wanted, LauncherSettings settings, GameDirectoryAccess paths)
    {
        EnsureLaunchDiagnostics();
        foreach (string line in DescribeDiagnostics().Split('\n'))
            job.Log(line);
        job.Log($"完整性：{LauncherIntegrity.Describe()}");
        if (settings.GameDir.Length == 0)
            job.Log("游戏目录：未设置（「设置 → 游戏目录」）", "warn");
        else
            job.Log($"游戏目录：{settings.GameDir}（游戏程序：{paths.GameExePath()}）");
        job.Log($"选中仓库：{repo}（版本 {wanted}）");
        if (Broken)
            job.Log($"日志写入失败：{LauncherLog.LastWriteFailure}（本次诊断可能只剩界面上的这几行）", "error");
    }

}
