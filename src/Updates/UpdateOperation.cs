namespace LauncherVI;

// UI-thread ownership shared by feed checks, required updates and install dialogs.
// The caller owns the source and disposes it after releasing its operation.
internal sealed class UpdateOperation
{
    private CancellationTokenSource? _owner;
    internal bool Busy => _owner is not null;
    internal bool Automatic { get; private set; }

    internal bool TryBegin(CancellationTokenSource action, bool automatic = false)
    {
        if (Busy) return false;
        _owner = action;
        Automatic = automatic;
        return true;
    }

    internal bool Owns(CancellationTokenSource action) => ReferenceEquals(_owner, action);

    internal bool End(CancellationTokenSource action)
    {
        if (!Owns(action)) return false;
        _owner = null;
        Automatic = false;
        return true;
    }

    internal void CancelAutomatic()
    {
        if (Automatic && _owner is { } action) _ = CancelAsync(action);
    }

    internal void Stop()
    {
        if (_owner is not { } action) return;
        End(action);
        _ = CancelAsync(action);
    }

    private static async Task CancelAsync(CancellationTokenSource action)
    {
        try { await action.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* A faulty subscriber cannot block the next operation. */ }
    }
}
