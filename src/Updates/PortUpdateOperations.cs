namespace LauncherVI;

internal enum PortCheckDecision { Skip, Defer, Checking, Updating, Offline, Start }

// State transitions run on the caller's dispatcher. Cancellation callbacks run off it.
internal sealed class PortUpdateOperations : IDisposable
{
    private readonly List<CancellationTokenSource> _operations = [];
    private CancellationTokenSource? _check;
    private bool _closed;
    private bool _checkingWorkshop;
    private bool _workshopStarted;
    internal bool Running => _operations.Count != 0;
    internal bool Checking => _check is not null;

    internal static (string Repo, string? Version)[] Snapshot(IEnumerable<string> repos,
        Func<string, bool> updating, Func<string, string?> version) =>
        repos.Distinct(StringComparer.OrdinalIgnoreCase).Where(repo => !updating(repo))
            .Select(repo => (repo, version(repo))).ToArray();

    internal PortCheckDecision Decide(bool automatic, bool autoCheck, bool playing, bool dialogOpen, bool offline)
    {
        if (_closed || (automatic && !autoCheck)) return PortCheckDecision.Skip;
        if (automatic && playing) return PortCheckDecision.Defer;
        if (Running || dialogOpen)
            return automatic ? PortCheckDecision.Skip :
                Checking ? PortCheckDecision.Checking : PortCheckDecision.Updating;
        return !automatic && offline ? PortCheckDecision.Offline : PortCheckDecision.Start;
    }

    internal async Task<bool> CheckAsync<T>(bool automatic, CancellationToken lifetime,
        Func<CancellationToken, Task<T>> check, Action<T> publish,
        Func<bool> canApply, Func<T, CancellationToken, Task> apply)
    {
        using var action = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        Begin(action, checking: true);
        try
        {
            action.Token.ThrowIfCancellationRequested();
            var result = await check(action.Token);
            action.Token.ThrowIfCancellationRequested();
            publish(result);
            if (automatic && !action.IsCancellationRequested && canApply())
                await apply(result, action.Token);
            return !action.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (action.IsCancellationRequested)
        {
            return false;
        }
        finally { End(action); }
    }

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

    internal void CancelCurrent()
    {
        if (_operations.LastOrDefault() is { } action) _ = UpdateOperation.CancelAsync(action);
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        foreach (var action in _operations.ToArray())
            _ = UpdateOperation.CancelAsync(action);
    }
}
