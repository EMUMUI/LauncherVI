namespace LauncherVI;

// Window-scoped notifications. Publishers pass a snapshot, and each receiver owns its fault boundary.
internal sealed class ModuleEvent<T> : IModuleNotifications<T>
{
    private event Action<T>? Received;
    private bool _delivering;
    private Queue<(Action<T> Receivers, T Snapshot)>? _pending;

    public void Subscribe(ModuleLifetime receiver, string operation, Action<T> handle)
    {
        void Deliver(T value) => receiver.TryRun(operation, () => handle(value));
        Received += Deliver;
        receiver.OnClose(operation, () => Received -= Deliver);
    }

    internal void Publish(T snapshot)
    {
        if (Received is not { } receivers) return;
        if (_delivering)
        {
            // Finish this notification before a synchronous refresh can overtake it.
            // Keep the subscriber set from publication time, including its stop guards.
            (_pending ??= new()).Enqueue((receivers, snapshot));
            return;
        }

        _delivering = true;
        try
        {
            receivers(snapshot);
            while (_pending is not null && _pending.TryDequeue(out var next))
                next.Receivers(next.Snapshot);
        }
        finally
        {
            _pending?.Clear();
            _delivering = false;
        }
    }
}
