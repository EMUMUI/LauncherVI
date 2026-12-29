using LauncherVI.Engine;

namespace LauncherVI;

internal sealed record WorkshopPluginUpdate(WorkshopItem Item, string InstalledVersion);
internal enum ModUpdatePhase { Idle, Queued, Active, Done, Failed }
internal readonly record struct WorkshopModProgress(WorkshopModUpdate Update, ModUpdatePhase Phase, double Ratio, string Message);

// The title bar only needs counts. Keep the actual catalog and installation records in the panes.
internal interface IWorkshopUpdateCounts
{
    int ModCount { get; }
    int PluginCount { get; }
}

internal sealed record WorkshopUpdateSnapshot(IReadOnlyList<WorkshopItem> Catalog, IReadOnlyList<WorkshopModUpdate> Mods,
    IReadOnlyList<WorkshopPluginUpdate> Plugins) : IWorkshopUpdateCounts
{
    public int ModCount { get; } = WorkshopModUpdate.ModCount(Mods);
    public int PluginCount { get; } = Plugins.Count;
}

// A check has a single result. An observer's failure belongs to that observer, never to the check.
internal sealed class WorkshopUpdateNotifications
{
    private readonly ModuleEvent<WorkshopUpdateSnapshot> _checked = new();
    private readonly ModuleEvent<string> _failed = new();
    private readonly ModuleEvent<WorkshopModProgress> _progress = new();

    internal IModuleNotifications<WorkshopUpdateSnapshot> Checked => _checked;
    internal IModuleNotifications<string> Failed => _failed;
    internal IModuleNotifications<WorkshopModProgress> Progress => _progress;

    internal void ReportFailure(string message) => _failed.Publish(message);
    internal void ReportProgress(WorkshopModProgress progress) => _progress.Publish(progress);

    internal async Task<IReadOnlyList<WorkshopModUpdate>> CheckAsync(Func<Task<WorkshopUpdateSnapshot?>> read,
        Func<bool> current, bool interactive, Func<string> failureMessage)
    {
        WorkshopUpdateSnapshot? result;
        try { result = await read().ConfigureAwait(true); }
        catch (Exception error)
        {
            if (!current()) return [];
            LauncherLog.Write("workshop", $"Workshop update check failed: {error.GetType().Name}");
            ReportFailure(failureMessage());
            if (interactive) throw;
            return [];
        }
        if (result is null || !current()) return [];
        _checked.Publish(result);
        return result.Mods;
    }
}
