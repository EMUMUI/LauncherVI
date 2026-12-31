using LauncherVI;

internal static class StartupChecks
{
    internal static async Task RunAsync(Action<bool, string> assert)
    {
        await CheckTaskCenterAsync(assert);
        await CheckPortLifecycleAsync(assert);
        using (var schedule = new PortUpdateOperations())
        {
            var old = schedule.Rearm(true, 1);
            var pendingStartup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var startup = schedule.ScheduleWorkshopAsync(pendingStartup.Task, () => throw new Exception("stale startup"));
            var disabled = schedule.Rearm(false, 10);
            var active = schedule.Rearm(true, 0);
            pendingStartup.SetResult();
            await startup;
            assert(old.Interval.TotalMinutes == 5 && disabled.Interval == TimeSpan.Zero && active.Interval.TotalMinutes == 60,
                "repository interval minimum, disable and default");
            assert(!schedule.Due(old.Generation, () => throw new Exception()) && schedule.Due(active.Generation, () => true),
                "superseded port timers cannot poll after re-enable");
            bool manual = false;
            await schedule.CheckWorkshopAsync(() => Task.FromResult(manual = true));
            schedule.Dispose();
            assert(manual && !schedule.Due(active.Generation, () => true), "manual workshop survives reset and shutdown blocks timers");
        }
        using var ports = new PortUpdateOperations();
        var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scheduled = ports.ScheduleWorkshopAsync(delay.Task, () => throw new Exception("duplicate startup check"));
        var workshop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = ports.CheckWorkshopAsync(() => workshop.Task);
        await ports.CheckWorkshopAsync(() => throw new Exception("duplicate workshop check"));
        bool checkedPort = false;
        await ports.ScheduleAsync(TimeSpan.Zero, default, () => Task.FromResult(checkedPort = true));
        assert(checkedPort && !waiting.IsCompleted, "port check completes while workshop waits");
        workshop.SetResult();
        await waiting;
        delay.SetResult();
        await scheduled;
        assert(waiting.IsCompletedSuccessfully, "manual check supersedes delayed workshop startup");
        using var applyA = new CancellationTokenSource();
        using var applyB = new CancellationTokenSource();
        ports.Begin(applyA, checking: false);
        ports.Begin(applyB, checking: false);
        ports.End(applyB);
        ports.CancelCurrent();
        assert(applyA.IsCancellationRequested && !applyB.IsCancellationRequested, "previous update remains cancellable");
        ports.End(applyA);
        using var check = new CancellationTokenSource();
        using var fault = check.Token.Register(() => throw new IOException());
        ports.Begin(check, checking: true);
        ports.Begin(applyB, checking: false);
        ports.Dispose();
        await ports.ScheduleAsync(TimeSpan.Zero, default, () => throw new Exception("late update"));
        assert(check.IsCancellationRequested && applyB.IsCancellationRequested, "all updates cancelled despite failing callback");

        var background = new UpdateOperation();
        using var oldDownload = new CancellationTokenSource();
        using var nextDownload = new CancellationTokenSource();
        using var unblock = new ManualResetEventSlim();
        var cancelling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var downloadRegistration = oldDownload.Token.Register(() =>
        {
            cancelling.SetResult();
            unblock.Wait(TimeSpan.FromSeconds(5));
        });
        background.TryBegin(oldDownload, automatic: true);
        background.Stop();
        await cancelling.Task.WaitAsync(TimeSpan.FromSeconds(3));
        try
        {
            assert(background.TryBegin(nextDownload) && !background.End(oldDownload) &&
                background.Owns(nextDownload), "blocked old download cannot release new ownership");
        }
        finally { unblock.Set(); }
        background.End(nextDownload);

        var operation = new UpdateOperation();
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        assert(operation.TryBegin(first, automatic: true) && !operation.TryBegin(second), "exclusive update ownership");
        operation.CancelAutomatic();
        assert(first.IsCancellationRequested && operation.End(first), "cancel automatic check");
        assert(operation.TryBegin(second) && !operation.End(first) && operation.Owns(second), "late release cannot end another update");
        operation.CancelAutomatic();
        assert(!second.IsCancellationRequested, "manual update survives mode change");
        using var registration = second.Token.Register(() => throw new IOException());
        try { operation.Stop(); }
        catch (AggregateException) { }
        assert(!operation.Busy && second.IsCancellationRequested, "release before throwing cancellation callback");

        foreach (string scenario in new[] { "normal", "same-tag", "closed", "cancel", "preview", "reject", "save-switch", "cancel-switch" })
        {
            var firstRelease = new { Version = "2.0" };
            var available = firstRelease;
            using var dialogToken = new CancellationTokenSource();
            var dialog = new UpdateDialogSession<object>(scenario == "preview" ? null : firstRelease,
                () => available, () => scenario != "closed" && !dialogToken.IsCancellationRequested);
            if (scenario == "same-tag") available = new { Version = "2.0" };
            if (scenario == "cancel") dialogToken.Cancel();
            bool allowed = scenario is "normal" or "reject" or "save-switch" or "cancel-switch";
            bool install = dialog.Target != null;
            string callsMade = "";
            bool dismissed = dialog.Ignore(() =>
            {
                callsMade += "save";
                if (scenario == "save-switch") available = new { Version = "2.0" };
                return scenario != "reject";
            }, () =>
            {
                callsMade += "cancel";
                if (scenario == "cancel-switch") available = new { Version = "2.0" };
            }, () => callsMade += "clear");
            assert(install == allowed && dismissed == (scenario != "reject") && callsMade == (scenario switch
            {
                "normal" => "savecancelclear", "cancel-switch" => "savecancel",
                "reject" or "save-switch" => "save", _ => ""
            }), $"update dialog release {scenario}");
        }
        foreach (var mode in new[] { "manual", "foreground", "silent", "prompt", "reject", "fault" })
        {
            using var modeCheckToken = new CancellationTokenSource();
            using var downloadToken = new CancellationTokenSource();
            var modeCheck = new UpdateOperation();
            var modeDownload = new UpdateOperation();
            modeCheck.TryBegin(modeCheckToken, automatic: mode != "foreground");
            modeDownload.TryBegin(downloadToken);
            int notes = 0, invalidated = 0, resumed = 0, errors = 0;
            using var owner = new ModuleManager(_ => errors++);
            var startup = new StartupUpdateCheck();
            var result = startup.ChangeMode(mode is "manual" or "foreground" or "reject", mode == "silent",
                () => mode != "reject", () => false, modeCheck, modeDownload, () => notes++,
                () => owner.Update.TryRun("update.invalidate", () =>
                {
                    invalidated++;
                    if (mode == "fault") throw new IOException();
                }), () => resumed++);
            bool stopped = mode is not ("silent" or "reject");
            assert(result == (mode == "reject" ? StartupUpdateCheck.ModeChange.Rejected :
                stopped ? StartupUpdateCheck.ModeChange.Stopped : StartupUpdateCheck.ModeChange.Resumed) &&
                modeDownload.Busy != stopped && downloadToken.IsCancellationRequested == stopped &&
                modeCheckToken.IsCancellationRequested == (mode == "manual") &&
                notes == (mode is "manual" or "foreground" ? 1 : 0) && invalidated == (stopped ? 1 : 0) &&
                resumed == (mode == "silent" ? 1 : 0) && errors == (mode == "fault" ? 1 : 0), $"update mode {mode}");
        }
        var start = new StartupUpdateCheck();
        var state = new StartupUpdateCheck.State(new object(), false, false, false, false, false);
        List<bool> calls = [];
        int resumes = 0, failures = 0;
        using var modules = new ModuleManager(_ => failures++);
        using var stop = new CancellationTokenSource();
        Task Run(Func<Task<bool>> restore) => modules.Update.RunAsync("updates", () =>
            start.RunAsync(TimeSpan.Zero, stop.Token, restore, () => state,
                manual => { calls.Add(manual); return Task.CompletedTask; }, () => resumes++, () => { }));
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Run(() => gate.Task);
        assert(start.DeferDuringRestore(true) && start.DeferDuringRestore(true), "manual checks deferred");
        gate.SetResult(true);
        await pending;
        assert(calls.SequenceEqual([true]) && resumes == 1 && !start.Restoring, "one manual check preserves staged release");
        await Run(() => throw new IOException());
        assert(failures == 1 && !start.Restoring, "restore exception contained");
        state = state with { GameActive = true };
        var idle = Run(() => Task.FromResult(false));
        assert(start.Waiting && calls.Count == 1, "startup check waits for game");
        state = state with { GameActive = false };
        start.Wake();
        await idle.WaitAsync(TimeSpan.FromSeconds(3));
        assert(calls.SequenceEqual([true, false]), "automatic check after game ends");
        state = state with { Preparing = true };
        idle = Run(() => Task.FromResult(false));
        state = state with { Preparing = false, Release = new object() };
        start.Wake();
        await idle.WaitAsync(TimeSpan.FromSeconds(3));
        assert(calls.Count == 2, "stale automatic check skipped");
        state = state with { GameActive = true };
        idle = Run(() => Task.FromResult(false));
        stop.Cancel();
        await idle.WaitAsync(TimeSpan.FromSeconds(3));
        assert(!start.Waiting && failures == 1 && calls.Count == 2, "shutdown cancels idle check");
    }

    private static async Task CheckPortLifecycleAsync(Action<bool, string> assert)
    {
        using var ports = new PortUpdateOperations();
        string version = "v1";
        var targets = PortUpdateOperations.Snapshot(["one", "ONE", "two", "three"],
            repo => repo == "two", _ => version);
        version = "v2";
        assert(targets.Length == 2 && targets[0] == ("one", "v1") && targets[1] == ("three", "v1"),
            "port batch snapshots all versions before queueing and excludes duplicate or active targets");
        assert(ports.Decide(false, false, false, false, true) == PortCheckDecision.Offline &&
            ports.Decide(true, true, true, false, false) == PortCheckDecision.Defer &&
            ports.Decide(true, false, false, false, false) == PortCheckDecision.Skip &&
            ports.Decide(false, false, false, false, false) == PortCheckDecision.Start,
            "port admission respects game, automation and offline settings");
        var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int published = 0, applied = 0;
        bool permitted = true;
        Task<bool> Run(Task<int> result, bool automatic = true) => ports.CheckAsync(automatic, default,
            _ => result, value => published += value, () => permitted, (value, _) => Task.FromResult(applied += value));
        var first = Run(pending.Task);
        assert(ports.Decide(false, true, false, false, false) == PortCheckDecision.Checking,
            "manual check reports in-flight check");
        permitted = false;
        pending.SetResult(1);
        assert(await first && published == 1 && applied == 0 && !ports.Running,
            "automatic installation rechecks live eligibility");
        permitted = true;
        try { await Run(Task.FromException<int>(new IOException())); }
        catch (IOException) { }
        assert(!ports.Running && await Run(Task.FromResult(2), false) && applied == 0 &&
            await Run(Task.FromResult(3)) && published == 6 && applied == 3, "port retry and manual check isolation");
        var late = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = Run(late.Task);
        ports.CancelCurrent();
        late.SetResult(5);
        assert(!await cancelled && published == 6 && applied == 3 && !ports.Running,
            "late port response ignored after cancellation");

        using var blocked = new CancellationTokenSource();
        using var other = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = blocked.Token.Register(() =>
        {
            entered.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(8));
        });
        ports.Begin(blocked, false);
        ports.Begin(other, false);
        var close = Task.Run(ports.Dispose);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await close.WaitAsync(TimeSpan.FromSeconds(2));
            assert(other.IsCancellationRequested && ports.Decide(false, true, false, false, false) == PortCheckDecision.Skip,
                "blocked port cancellation cannot delay peer shutdown");
        }
        finally { release.Set(); }
    }

    private static async Task CheckTaskCenterAsync(Action<bool, string> assert)
    {
        using var modules = new ModuleManager(_ => { });
        var actions = new TaskCenterActions();
        int count = 0;
        Task Accept() => Task.FromResult(++count);
        foreach (var (first, second, owner) in new[]
        {
            (TitleUpdateKind.Repositories, TitleUpdateKind.Mods, modules.Repository),
            (TitleUpdateKind.Mods, TitleUpdateKind.Repositories, modules.Workshop),
            (TitleUpdateKind.Plugins, TitleUpdateKind.Launcher, modules.Plugin),
            (TitleUpdateKind.Launcher, TitleUpdateKind.Plugins, modules.Update)
        })
        {
            int before = count;
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var blocked = actions.RunAsync(modules, first, () => pending.Task);
            await actions.RunAsync(modules, first, Accept);
            await actions.RunAsync(modules, second, Accept);
            assert(count == before + 1 && !blocked.IsCompleted, $"independent task center action {second}");
            pending.SetException(new Exception("probe"));
            await blocked;
            await actions.RunAsync(modules, first, () => throw new OperationCanceledException());
            await actions.RunAsync(modules, first, Accept);
            assert(count == before + 2 && owner.Health.Failures == 1, $"task center fault and retry {first}");
        }
        modules.RequestStop();
        await actions.RunAsync(modules, TitleUpdateKind.Settings, Accept);
        assert(count == 8, "closed task center rejects navigation");
    }
}
