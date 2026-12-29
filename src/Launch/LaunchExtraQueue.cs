using LauncherVI.Engine;

namespace LauncherVI;

internal static class LaunchExtraQueue
{
    // Transfer ownership to the download tasks only after every row has been registered.
    internal static List<(T Extra, string Target, LauncherUpdateCoordinator.UpdateTaskHandle Handle)> Register<T>(
        LauncherUpdateCoordinator coordinator, string repo, IEnumerable<(T Extra, string Target, string Title)> selected,
        string queued, CancellationToken token)
    {
        var queuedExtras = new List<(T Extra, string Target, LauncherUpdateCoordinator.UpdateTaskHandle Handle)>();
        try
        {
            foreach (var (extra, target, title) in selected)
            {
                token.ThrowIfCancellationRequested();
                var handle = coordinator.Track("extra", title, repo, repo, isUpdate: false, parent: token);
                queuedExtras.Add((extra, target, handle));
                handle.ReportQueued(queued);
            }
            return queuedExtras;
        }
        catch
        {
            foreach (var entry in queuedExtras) entry.Handle.Dispose();
            throw;
        }
    }
}
