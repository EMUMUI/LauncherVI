namespace LauncherVI;

// Only the latest network lifetime matters. Never hold a host lock across OnNext.
internal sealed class NetworkSessionSubscription : IDisposable
{
    private readonly OnlineStatusTracker _status;
    private readonly IObserver<CancellationToken> _observer;
    private readonly object _gate = new();
    private bool _running = true;
    private bool _pending;
    private bool _disposed;

    internal NetworkSessionSubscription(OnlineStatusTracker status, IObserver<CancellationToken> observer)
    {
        _status = status;
        _observer = observer;
        status.Changed += Schedule;
        // The bundled client must know whether it can connect before Subscribe returns.
        try { observer.OnNext(status.NetworkToken); }
        catch { Dispose(); throw; }
        lock (_gate)
        {
            _running = _pending;
            if (_pending) _ = Task.Run(Drain);
        }
    }

    private void Schedule()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _pending = true;
            if (_running) return;
            _running = true;
            _ = Task.Run(Drain);
        }
    }

    private void Drain()
    {
        while (true)
        {
            lock (_gate)
            {
                if (_disposed || !_pending) { _running = false; return; }
                _pending = false;
            }
            try { _observer.OnNext(_status.NetworkToken); }
            catch (Exception) { /* The next session can still be delivered. */ }
        }
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        _status.Changed -= Schedule;
    }
}
