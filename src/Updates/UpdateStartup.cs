namespace LauncherVI;

internal sealed class UpdateStartup(ModuleLifetime update, bool probing, Func<CancellationToken, Task> reportHealth,
    Func<bool, CancellationToken, Task<bool>> promote)
{
    internal bool Probing => probing;
    private Task? _handshake;

    internal void Begin()
    {
        if (probing) _handshake ??= update.RunAsync("health", () => reportHealth(update.Token));
    }

    // Older helpers need a quiet module list while verifying the new process.
    internal async Task<bool> ReadyAsync(Action preload, int timeoutMs = 3000)
    {
        if (_handshake != null)
        {
            try { await _handshake.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), update.Token); }
            catch (TimeoutException) { /* The handshake remains observed by Update. */ }
            catch (OperationCanceledException) when (update.Token.IsCancellationRequested) { return false; }
            if (!update.Token.IsCancellationRequested) preload();
        }
        return !update.Token.IsCancellationRequested;
    }

    internal async Task PromoteAsync(ModuleLifetime plugins, Action cleanup, Action resume)
    {
        if (update.Token.IsCancellationRequested ||
            !await Task.Run(() => promote(probing, update.Token), update.Token)) return;
        plugins.TryRun("plugins.cleanup", cleanup);
        update.TryRun("update.resume", resume);
    }
}
