using LauncherVI.Engine;
using LauncherVI.Updates;

namespace LauncherVI;

// Only silent transfers accept task-center cancellation. The explicit install dialog
// supplies its own token. Neither path can publish a cancelled transfer as verified.
internal sealed class UpdatePackageTransfer(LauncherUpdateCoordinator coordinator, Func<string, string> text)
{
    internal async Task<string> DownloadAsync(UpdateFeedClient feed, UpdateRelease release,
        string staging, CancellationToken token, Action<long, long> progress, bool background)
    {
        using var task = coordinator.Track("launcher", text("taskCenterLauncher"), release.Version, canCancel: background);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, task.Token);
        string? package = null;
        try
        {
            // Keep feed verification, hashing and file writes off the window dispatcher.
            package = await Task.Run(() => feed.DownloadVerifiedAsync(release, staging, linked.Token, (received, total) =>
            {
                task.ReportBytes(received, total, restart: received == 0);
                progress(received, total);
            }), linked.Token);
            // A task-center cancellation can win after the ZIP was closed but before
            // this continuation runs. Ownership passes to the caller only on success.
            token.ThrowIfCancellationRequested();
            linked.Token.ThrowIfCancellationRequested();
            task.Complete(true, text("taskCenterVerified"));
            string verified = package;
            package = null;
            return verified;
        }
        catch (OperationCanceledException)
        {
            task.Cancelled(text("consoleStateCancelled"));
            throw;
        }
        finally
        {
            if (package is not null) UpdatePackageCleanup.Release(staging, package);
        }
    }
}
