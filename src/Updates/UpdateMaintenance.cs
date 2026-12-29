using System.Net.Http;
using LauncherVI.Engine;
using LauncherVI.Updates;

namespace LauncherVI;

internal static class UpdateMaintenance
{
    internal static async Task<bool> PromoteAsync(bool healthProbe, Func<bool> crashed, CancellationToken token)
    {
        string? install = UpdateWatchdog.TryGetCurrentInstallDirectory();
        if (install is null || (!healthProbe &&
            UpdateWatchdog.TryReadPendingUpdateForVersion(install, LauncherBuildInfo.Version) is null))
            return false;

        // UpdateHelper may still be publishing the pending record at the first health check.
        await Task.Delay(UpdateWatchdog.GetPromotionDelay(), token).ConfigureAwait(false);
        if (crashed()) return false;
        if (!Promote())
        {
            if (!healthProbe) return false;
            await Task.Delay(500, token).ConfigureAwait(false);
            if (!Promote()) return false;
        }
        LauncherLog.Write("update", "新版本已稳定运行并通过启动观察期");
        return true;

        bool Promote() => !token.IsCancellationRequested && !crashed() &&
            UpdateWatchdog.TryPromotePendingUpdate(install, LauncherBuildInfo.Version,
                message => LauncherLog.Warn("update", message));
    }

    internal static async Task ReclaimAsync(Func<string?> currentPackage, CancellationToken cancellationToken)
    {
        try
        {
            // Do not contend with the health handshake or make startup wait on disk I/O.
            await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
            UpdateHelperLauncher.CleanupPreviousRuns();
            if (!UpdateStaging.HasCustomUpdateRoot() && UpdateStaging.DefaultUpdateStagingDirectory() is { } staging)
                UpdatePackageCleanup.CleanupExpired(staging, currentPackage(), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    internal static async Task FlushPendingCrashReportsAsync(CancellationToken token)
    {
        string? installDir = UpdateWatchdog.TryGetCurrentInstallDirectory();
        string? runtimeCrashQueueDir = installDir is not null
            ? UpdateWatchdog.GetCrashQueueDirectory(installDir)
            : null;
        using var handler = LauncherConnectionHttp.CreateHandler(
            LauncherConnectionRuntime.Settings, LauncherNetworkScope.PublicWebsite);
        using var http = new HttpClient(OnlineOperation.Guard(handler)) { Timeout = Timeout.InfiniteTimeSpan };
        await LauncherCrashReporter.FlushPendingReportsAsync(runtimeCrashQueueDir, http, token)
            .ConfigureAwait(false);
    }

}
