using LauncherVI;

internal static class NetworkIsolationChecks
{
    private sealed class Observer(Action<CancellationToken> receive) : IObserver<CancellationToken>
    {
        public void OnNext(CancellationToken token) => receive(token);
        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
    }

    internal static async Task RunAsync(Action<bool, string> check)
    {
        var limit = TimeSpan.FromSeconds(5);
        var status = new OnlineStatusTracker(TimeProvider.System);
        var before = status.NetworkToken;
        int healthy = 0;
        status.Changed += () => throw new InvalidOperationException();
        status.Changed += () => healthy++;
        var cancelStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = before.Register(() =>
        {
            cancelStarted.SetResult();
            cancelRelease.Task.GetAwaiter().GetResult();
            throw new InvalidOperationException();
        });
        try
        {
            await Task.Run(() => status.SetManualOffline(true)).WaitAsync(limit);
            await cancelStarted.Task.WaitAsync(limit);
            check(before.IsCancellationRequested && healthy == 1, "Offline returns despite blocked cancellation and throwing listener");
            status.SetManualOffline(false);
            check(!status.NetworkToken.IsCancellationRequested && healthy == 2, "Reconnect before previous cancellation completes");
        }
        finally { cancelRelease.TrySetResult(); }

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        using var session = new NetworkSessionSubscription(status, new Observer(token =>
        {
            switch (Interlocked.Increment(ref calls))
            {
                case 1: return;
                case 2:
                    entered.SetResult();
                    release.Task.GetAwaiter().GetResult();
                    throw new InvalidOperationException();
                default: resumed.TrySetResult(token); break;
            }
        }));
        check(calls == 1, "Initial session delivered synchronously");
        try
        {
            await Task.Run(() => status.SetManualOffline(true)).WaitAsync(limit);
            await entered.Task.WaitAsync(limit);
            status.SetManualOffline(false);
            status.SetManualOffline(true);
            status.SetManualOffline(false);
        }
        finally { release.TrySetResult(); }
        check(await resumed.Task.WaitAsync(limit) == status.NetworkToken && calls == 3,
            "Observer resumes with only the latest session after a fault");

        var busy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stuck = new NetworkSessionSubscription(status, new Observer(token =>
        {
            if (!token.IsCancellationRequested) return;
            busy.SetResult();
            finish.Task.GetAwaiter().GetResult();
        }));
        try
        {
            await Task.Run(() => status.SetManualOffline(true)).WaitAsync(limit);
            await busy.Task.WaitAsync(limit);
            await Task.Run(stuck.Dispose).WaitAsync(limit);
            check(status.Current.ManualOffline, "Unsubscribe while callback is blocked");
        }
        finally { finish.TrySetResult(); }
    }
}
