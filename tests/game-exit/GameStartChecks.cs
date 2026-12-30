using System.Diagnostics;
using LauncherVI;

internal static class GameStartChecks
{
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static async Task RunAsync(Action<bool, string> check)
    {
        var clock = new Clock();
        var started = new List<int>();
        var sessions = new LaunchSessions(clock, _ => { }, info => started.Add(info.ProcessId), _ => { }, _ => { });
        using var stop = new CancellationTokenSource();
        var direct = sessions.Begin(new() { RepositoryId = "direct" });
        var ordinary = await GameProcessHandoff.StartAsync(direct, () =>
        {
            stop.Cancel();
            return Process.GetCurrentProcess();
        }, null, _ => false, stop.Token, clock);
        check(ordinary?.Process == sessions.Current && ordinary?.StartedAt == DateTimeOffset.UnixEpoch &&
            direct.HasStartedGame && started.SequenceEqual([Environment.ProcessId]) &&
            sessions.Game.IsRunning && sessions.Game.Overrides.Count == 0,
            "a game started during cancellation still has a session");
        direct.Finish(0);
        var blocked = sessions.Begin(new() { RepositoryId = "cancelled" });
        try
        {
            await GameProcessHandoff.StartAsync(blocked, () => throw new Exception("started after stop"), null,
                _ => false, stop.Token, clock);
            throw new Exception("cancelled start was not rejected");
        }
        catch (OperationCanceledException) { blocked.AbortPreparation(); }
        check(sessions.Current is null && started.Count == 1, "pre-start cancellation has no game notification");

        var stale = sessions.Begin(new() { RepositoryId = "stale" });
        try
        {
            await GameProcessHandoff.StartAsync(stale, () => throw new Exception("started obsolete deployment"),
                null, _ => false, default, clock, () => false);
            throw new Exception("obsolete launch accepted");
        }
        catch (OperationCanceledException) { stale.AbortPreparation(); }
        check(sessions.Current is null && started.Count == 1, "stale deployment cannot start a process");

        foreach (string path in new[] { "game", "missing", "cancelled", "replaced", "closing" })
        {
            using var cancellation = new CancellationTokenSource();
            var attempt = sessions.Begin(new() { RepositoryId = "wrapper" });
            var waiting = new TaskCompletionSource<Process?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var wrapper = Process.GetCurrentProcess();
            var handoff = GameProcessHandoff.StartAsync(attempt, () => wrapper, (_, _) => waiting.Task,
                _ => path == "closing", cancellation.Token, clock);
            check(sessions.Current == wrapper && !attempt.HasStartedGame && !sessions.Game.IsRunning,
                "preparation remains cancellable without announcing a game");
            clock.Now = clock.Now.AddSeconds(30);
            var child = path == "missing" ? null : Process.GetCurrentProcess();
            if (path == "cancelled") cancellation.Cancel();
            if (path == "replaced") sessions.Begin(new() { RepositoryId = "other" }).AbortPreparation();
            int before = started.Count;
            waiting.SetResult(child);
            try
            {
                var result = await handoff;
                check(path == "game" ? result?.Process == child && result?.StartedAt == clock.Now &&
                    started.Count == before + 1 && sessions.Current == child :
                    path == "missing" && result is null && started.Count == before && sessions.Current == wrapper,
                    $"wrapper result and launch time: {path}");
            }
            catch (OperationCanceledException) when (path is "cancelled" or "replaced" or "closing")
            {
                check(sessions.Current == wrapper && !attempt.HasStartedGame && started.Count == before,
                    $"late child cannot replace a stopped wrapper: {path}");
                try { _ = child!.Id; throw new Exception("late handle leaked"); }
                catch (InvalidOperationException) { check(true, "unclaimed child handle released"); }
            }
            finally { attempt.Finish(null); }
        }
    }
}
