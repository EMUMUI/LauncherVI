namespace LauncherVI;

// UI-thread coordinator. A change in release identity invalidates delayed work.
internal sealed class StartupUpdateCheck
{
    internal readonly record struct State(object? Release, bool Closing, bool Manual, bool Prepared,
        bool GameActive, bool Preparing);
    private bool _pending;
    private TaskCompletionSource? _idle;
    internal bool Restoring { get; private set; }
    internal bool Waiting => _idle is not null;
    internal void Wake() => _idle?.TrySetResult();

    internal bool DeferDuringRestore(bool interactive)
    {
        if (!Restoring) return false;
        _pending |= interactive;
        return true;
    }

    internal async Task RunAsync(TimeSpan delay, CancellationToken token, Func<Task<bool>> restore,
        Func<State> read, Func<bool, Task> check, Action resume, Action deferResume)
    {
        token.ThrowIfCancellationRequested();
        Restoring = true;
        bool restored;
        try { restored = await restore(); }
        finally { Restoring = false; }
        if (token.IsCancellationRequested || read().Closing) return;
        var initial = read();
        if (_pending)
        {
            _pending = false;
            await check(true);
            // A failed manual check must not disarm a restored silent package.
            if (restored && !token.IsCancellationRequested && !read().Closing &&
                ReferenceEquals(initial.Release, read().Release)) resume();
            return;
        }
        if (initial.Manual) return;
        if (restored) resume();
        await Task.Delay(delay, token);
        while (!token.IsCancellationRequested)
        {
            var state = read();
            if (state.Closing || state.Manual || state.Prepared ||
                !ReferenceEquals(initial.Release, state.Release)) return;
            if (!state.GameActive && !state.Preparing)
            {
                await check(false);
                return;
            }
            _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                if (state.GameActive) deferResume();
                await _idle.Task.WaitAsync(token);
            }
            finally { _idle = null; }
        }
    }
}
