using System.IO;
using System.Net.Http;
using LauncherVI.Engine;

namespace LauncherVI;

internal static class OperationReports
{
    // Use a separate, bounded queue so a broken download cannot evict a process crash.
    private static readonly SemaphoreSlim FailureFlush = new(1, 1);
    private static readonly object FailureWrite = new();
    private static string FailureQueue => Path.Combine(LauncherPaths.CrashQueueDir, "operations");

    internal static void ReportLaunchFailure(string stage, string? detail = null, Exception? error = null,
        int? exitCode = null, string? repo = null, string? operation = null, double? elapsedSeconds = null,
        LauncherNativeFault? nativeExit = null, string? runVersion = null, RepositoryDownloadTrace? download = null)
    {
        try
        {
            var known = Program.Runtime.Repositories.Current?.Repositories.FirstOrDefault(
                r => string.Equals(r.Repo, repo, StringComparison.OrdinalIgnoreCase));
            string? installed = known is null ? null : runVersion ?? Program.Runtime.Settings.FindInstalled(known.Repo)?.Version;
            string locale = Program.Runtime.Settings.Ui.Language ?? "";
            var context = download is null || known is null ? null : new CrashOperation(
                TargetVersion: download.TargetVersion, TargetBuild: download.TargetBuild, AssetId: download.AssetId,
                DownloadSource: download.CancelledFallbackByUser ? "cc" : download.Source,
                FallbackResult: download.Fallback, UserCancelled: download.CancelledFallbackByUser);
            var report = LauncherFailureReport.Create(stage, detail, error, exitCode, known?.Repo, operation, elapsedSeconds, installed, context);
            if (report is null || !report.ShouldQueue(Environment.TickCount64)) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    var fault = stage == "launch-early-exit" && known is not null && nativeExit is { } identity
                        ? await identity.FindAsync().ConfigureAwait(false) : null;
                    lock (FailureWrite)
                        if (report.Write(LauncherBuildInfo.Version, FailureQueue, locale, fault) is null) return;
                    await FlushOperationReportsAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Operation receipt: " + ex.GetType().Name); }
            });
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Operation context: " + ex.GetType().Name); }
    }

    internal static async Task FlushOperationReportsAsync(CancellationToken cancellation)
    {
        if (!Directory.Exists(FailureQueue) || !await FailureFlush.WaitAsync(0, cancellation).ConfigureAwait(false)) return;
        try
        {
            using var handler = LauncherConnectionHttp.CreateHandler(
                LauncherConnectionRuntime.Settings, LauncherNetworkScope.PublicWebsite);
            using var http = new HttpClient(OnlineOperation.Guard(handler)) { Timeout = Timeout.InfiniteTimeSpan };
            await LauncherCrashReporter.FlushPendingReportsAsync([FailureQueue], null, http, cancellation)
                .ConfigureAwait(false);
        }
        finally { FailureFlush.Release(); }
    }
}
