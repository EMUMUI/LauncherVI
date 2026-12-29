using LauncherVI.Engine;

namespace LauncherVI;

// Shared by desktop and MCP. Never publish an unbound repository lock during startup.
internal static partial class LauncherWorkshopStore
{
    internal static IDisposable? TryBeginModUpdate() => Program.Runtime.PortOperation.TryEnterUpdate();

    internal static bool SkipModVersion(string id, string version) =>
        LauncherSettingsChanges.SkipModVersion(id, version);

    internal static Func<string, CancellationToken, Task<IDisposable>> AcquireRepoWriteLock { get; } =
        (repo, token) => Program.Runtime.UpdateCoordinator.AcquireRepoWriteLockAsync(repo, token);

    internal static Func<string, string, bool> IsModVersionSkipped { get; } =
        (id, version) => Program.Runtime.Settings.Updates.IsModVersionSkipped(id, version);

    internal static Func<WorkshopInstalledRecord, WorkshopInstalledRecord, LauncherModRollback.PendingSnapshot?>
        CaptureRollbackSnapshot { get; } = LauncherModRollback.CaptureBeforeUpdate;
}
