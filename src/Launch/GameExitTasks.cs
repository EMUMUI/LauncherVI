namespace LauncherVI;

internal static class GameExitTasks
{
    internal static async Task CompleteAsync(ModuleLifetime lifetime, bool deferExit,
        Func<Task> report, Func<Task> snapshot, Task metrics)
    {
        var all = Task.WhenAll(
            lifetime.RunAsync("game.report", report),
            lifetime.RunAsync("game.snapshot", snapshot),
            lifetime.ObserveAsync("game.metrics", metrics));
        if (deferExit && !Environment.HasShutdownStarted)
            await Task.WhenAny(all, Task.Delay(1000)).ConfigureAwait(false);
    }
}
