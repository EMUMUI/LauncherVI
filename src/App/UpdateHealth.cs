using System.Diagnostics;
using System.IO;
using LauncherVI.Engine;
using LauncherVI.Updates;

namespace LauncherVI;

internal static class UpdateHealth
{
    internal static bool IsUpdateHealthProbeActive()
    {
        string[] arguments = Environment.GetCommandLineArgs();
        return arguments.Length > 1 && arguments[1] == "--launchervi-health-v1";
    }

    internal static async Task ReportUpdateHealthIfRequestedAsync(CancellationToken cancellation, Action onReady)
    {
        string[] arguments = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (arguments.Length == 0 || arguments[0] != "--launchervi-health-v1")
            return;

        try
        {
            // 放到线程池执行：不占用也不等待 WinUI DispatcherQueue，避免启动阶段插件/主题渲染阻塞握手。
            bool ready = await Task.Run(
                () => UpdateHealthReporter.ReportIfRequestedAsync(arguments, cancellation),
                cancellation).ConfigureAwait(false);
            LauncherLog.Write("update", ready
                ? $"自更新健康检查握手完成（READY，version={arguments.ElementAtOrDefault(3) ?? "?"}）"
                : "自更新健康检查握手未收到 READY 确认");
            if (ready)
                onReady();
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or TimeoutException or ArgumentException)
        {
            LauncherLog.Write("update", $"自更新健康检查握手失败：{error.GetType().Name}: {error.Message}");
            Trace.TraceError("Update health handshake failed: {0}", error.GetType().Name);
        }
    }
}
