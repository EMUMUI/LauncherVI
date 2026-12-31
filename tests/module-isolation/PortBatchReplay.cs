#if MODULE_FAULT_TESTS
using LauncherVI.Engine;

namespace LauncherVI;

internal static class PortBatchReplay
{
    internal static async Task RunAsync(CancellationToken token)
    {
        var ports = new LauncherPortOperation();
        var queue = new LauncherUpdateCoordinator(() => 1);
        bool online = true;
        int accesses = 0;
        Exception Unexpected()
        {
            accesses++;
            return new InvalidOperationException("Unexpected repository access");
        }
        var registration = new LauncherRepositoryRegistration((_, _) => throw Unexpected(),
            () => throw Unexpected(), () => throw Unexpected(), (_, _) => throw Unexpected(),
            _ => throw Unexpected(), (_, _, _, _) => throw Unexpected());
        using var modules = new ModuleManager(_ => accesses++);
        var reports = new OperationReports(modules.Core, () => throw Unexpected(), () => throw Unexpected(),
            () => throw Unexpected());
        var batch = new PortUpdateBatch(reports, ports, queue, new LauncherJobManager(), registration,
            key => key, _ => { }, () => true, () => true, () => online);
        var pending = new UpdateCheckResult { Updates = [new() { Repo = "probe", LatestVersion = "1" }] };
        Task<PortUpdateBatch.Outcome> operation;
        using (await queue.AcquireSlotAsync(token))
        {
            operation = batch.ApplyAsync(["probe", "PROBE"], pending, true, token,
                (_, _, _) => { }, (_, _, _) => throw Unexpected(), (_, _, _, _, _) => throw Unexpected());
            if (!ports.IsBusy || operation.IsCompleted || queue.GetSnapshots() is not [{ IsQueued: true, Subtitle: "1" }])
                throw new InvalidOperationException("Port queue not occupied");
            online = false;
        }
        var outcome = await operation.WaitAsync(TimeSpan.FromSeconds(4), token);
        using var exclusive = ports.TryEnter();
        using var next = await queue.AcquireSlotAsync(token).WaitAsync(TimeSpan.FromSeconds(4), token);
        if (outcome != default || accesses != 0 || exclusive == null || queue.IsRepoUpdating("probe") ||
            queue.GetSnapshots() is not [{ IsCancelled: true, IsActive: false }])
            throw new InvalidOperationException("Port cancellation leaked state");
        LauncherLog.Write("modules", "port batch passed");
    }
}
#endif
