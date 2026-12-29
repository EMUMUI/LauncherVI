using LauncherVI.Engine;

namespace LauncherVI;

// Only the isolated fixture may replace individual services.
internal static partial class LauncherWorkshopStore
{
    internal static IDisposable? TryBeginModUpdate() => LauncherRuntime.PortOperation.TryEnterUpdate();

    internal static bool SkipModVersion(string id, string version)
    {
        LauncherRuntime.Settings.Updates.SkippedModVersions[id] = version;
        LauncherRuntime.Save();
        return true;
    }

    internal static Func<string, CancellationToken, Task<IDisposable>>? AcquireRepoWriteLock { get; set; }
    internal static Func<string, string, bool>? IsModVersionSkipped { get; set; }
    internal static Func<WorkshopInstalledRecord, WorkshopInstalledRecord, LauncherModRollback.PendingSnapshot?>
        CaptureRollbackSnapshot { get; set; } = LauncherModRollback.CaptureBeforeUpdate;
}
