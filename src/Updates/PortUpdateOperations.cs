namespace LauncherVI;

// Operations are registered and released on the UI thread. Each caller owns its CTS.
internal sealed class PortUpdateOperations : IDisposable
{
    private readonly List<CancellationTokenSource> _operations = [];
    private CancellationTokenSource? _check;
    private bool _closed;
    private bool _checkingWorkshop;
    private bool _workshopStarted;
    internal bool Running => _operations.Count != 0;
    internal bool Checking => _check is not null;

    internal async Task ScheduleAsync(TimeSpan delay, CancellationToken token, Func<Task> check)
    {
        await Task.Delay(delay, token);
        if (!_closed && !Running && !token.IsCancellationRequested) await check();
    }

    internal async Task ScheduleWorkshopAsync(Task delay, Func<Task> check)
    {
        await delay;
        if (!_workshopStarted) await CheckWorkshopAsync(check);
    }

    internal async Task CheckWorkshopAsync(Func<Task> check)
    {
        if (_closed || _checkingWorkshop) return;
        _workshopStarted = true;
        _checkingWorkshop = true;
        try { await check(); }
        finally { _checkingWorkshop = false; }
    }

    internal void Begin(CancellationTokenSource action, bool checking)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (checking && Running) throw new InvalidOperationException("Update already active");
        if (checking) _check = action;
        _operations.Add(action);
    }

    internal void End(CancellationTokenSource action)
    {
        if (ReferenceEquals(_check, action)) _check = null;
        _operations.Remove(action);
    }

    internal void CancelCurrent() => _operations.LastOrDefault()?.Cancel();

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        foreach (var action in _operations.ToArray())
        {
            try { action.Cancel(); }
            catch (AggregateException) { /* Other operations must still be cancelled. */ }
        }
    }
}
