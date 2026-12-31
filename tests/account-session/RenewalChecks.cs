using LauncherVI;
using Snapshot = LauncherVI.LauncherSessionState.Snapshot;

internal static class RenewalChecks
{
    internal static async Task RunAsync()
    {
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            Console.WriteLine("PASS renewal " + name);
        }

        using var stop = new CancellationTokenSource();
        var profile = new LauncherAccount("user", "test", "", []) { Uid = 10 };
        var session = new Snapshot(10, "local-placeholder", null);
        var delayed = new TaskCompletionSource<LauncherRenewalOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0, updates = 0;
        var coordinator = new AccountRenewal(() => profile, () => session, () => false,
            (_, _, _) => ++requests == 1 ? delayed.Task : Task.FromResult(LauncherRenewalOutcome.TransientFailure),
            (_, _, _) => updates++, stop.Token, TimeProvider.System, () => default);
        var previous = coordinator.ForPluginAsync(session.Token!, default);
        var queued = coordinator.ForRequestAsync(session, default);
        await coordinator.TickAsync().WaitAsync(TimeSpan.FromSeconds(1));
        Check(requests == 1 && !queued.IsCompleted, "timer skips overlapping work");
        session = new Snapshot(10, "local-placeholder", null);
        await coordinator.ForPluginAsync(session.Token!, default).WaitAsync(TimeSpan.FromSeconds(1));
        Check(requests == 2, "fresh login does not inherit wait or cooldown");
        await coordinator.ForPluginAsync(session.Token!, default);
        Check(requests == 2, "duplicate rejection rate limited");
        delayed.SetResult(LauncherRenewalOutcome.Rejected);
        Check(!await previous && !await queued && updates == 0, "late response and queued work discarded");

        foreach (var mode in new[] { "unbind", "offline", "obsolete", "renewed" })
        {
            var login = new Snapshot(profile.Uid, "test", null);
            var answer = new TaskCompletionSource<LauncherRenewalOutcome>();
            int notifications = 0;
            bool bound = true, offline = false;
            var probe = new AccountRenewal(() => bound ? profile : null, () => login, () => offline,
                (_, _, _) => answer.Task, (_, _, _) => notifications++, default, TimeProvider.System, () => default);
            var pending = probe.ForPluginAsync(login.Token!, default);
            if (mode == "unbind") bound = false;
            if (mode == "offline") offline = true;
            if (mode is "obsolete" or "renewed") login = new(profile.Uid, "next", null, login.Login);
            answer.SetResult(mode == "obsolete" ? LauncherRenewalOutcome.Rejected : LauncherRenewalOutcome.Renewed);
            Check(await pending == (mode == "renewed") && notifications == (mode == "renewed" ? 1 : 0),
                "completion ownership " + mode);
        }

        using var connection = new CancellationTokenSource();
        var network = connection.Token;
        var request = new TaskCompletionSource<LauncherRenewalOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var switching = new AccountRenewal(() => profile, () => session, () => false,
            (_, _, _) => request.Task, (_, _, _) => updates++, default, TimeProvider.System, () => network);
        var before = switching.ForRequestAsync(session, default);
        var waiting = switching.ForPluginAsync(session.Token!, default);
        network = default;
        connection.Cancel();
        Check(!await waiting.WaitAsync(TimeSpan.FromSeconds(2)), "disconnect releases queued plugin");
        request.SetResult(LauncherRenewalOutcome.Renewed);
        Check(!await before && updates == 0, "reconnect discards late response");
        Check(await switching.ForRequestAsync(session, default) && updates == 1, "renewal resumes on new network");
        updates = 0;

        using var oldNetwork = new CancellationTokenSource();
        var link = oldNetwork.Token;
        int attempts = 0;
        var interrupted = new TaskCompletionSource<LauncherRenewalOutcome>();
        var reconnect = new AccountRenewal(() => profile, () => session, () => false,
            (_, _, _) => ++attempts == 1 ? interrupted.Task : Task.FromResult(LauncherRenewalOutcome.Renewed),
            (_, _, _) => { }, default, TimeProvider.System, () => link);
        var first = reconnect.ForPluginAsync(session.Token!, default);
        link = default;
        oldNetwork.Cancel();
        Check(!await first.WaitAsync(TimeSpan.FromSeconds(1)), "disconnect releases original caller before transport returns");
        var retry = reconnect.ForPluginAsync(session.Token!, default);
        Check(!retry.IsCompleted && attempts == 1, "reconnect keeps one renewal per login");
        interrupted.SetResult(LauncherRenewalOutcome.Renewed);
        Check(!await first && await retry && attempts == 2, "reconnect clears plugin cooldown");
        Check(!await reconnect.ForPluginAsync(session.Token!, default) && attempts == 2, "same network cooldown");

        var busy = new TaskCompletionSource<LauncherRenewalOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator = new AccountRenewal(() => profile, () => session, () => false, (_, _, _) => busy.Task,
            (_, _, _) => updates++, stop.Token, TimeProvider.System, () => default);
        var active = coordinator.ForRequestAsync(session, default);
        queued = coordinator.ForPluginAsync(session.Token!, default);
        stop.Cancel();
        Check(!await queued.WaitAsync(TimeSpan.FromSeconds(1)), "shutdown releases queued work");
        Check(!await active.WaitAsync(TimeSpan.FromSeconds(1)), "shutdown detaches active caller before transport returns");
        busy.SetResult(LauncherRenewalOutcome.Renewed);
        Check(!await active && updates == 0, "no publication after shutdown");
    }
}
