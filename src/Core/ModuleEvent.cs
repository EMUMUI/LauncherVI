namespace LauncherVI;

// Window-scoped notifications. Publishers pass a snapshot, and each receiver owns its fault boundary.
internal sealed class ModuleEvent<T> : IModuleNotifications<T>
{
    private event Action<T>? Received;

    public void Subscribe(ModuleLifetime receiver, string operation, Action<T> handle)
    {
        void Deliver(T value) => receiver.TryRun(operation, () => handle(value));
        Received += Deliver;
        receiver.OnClose(operation, () => Received -= Deliver);
    }

    internal void Publish(T snapshot) => Received?.Invoke(snapshot);
}
