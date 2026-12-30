namespace LauncherVI;

// Dispatcher-owned state. A route can change without changing the overall mode.
internal sealed class OnlineTransitions
{
    private long? _route;
    internal OnlineMode? Mode { get; private set; }

    internal void Apply(ModuleManager modules, OnlineStatusSnapshot status, Action account,
        Action reconnect, Action presence, Action warning)
    {
        if (modules.Stopping) return;
        bool routeChanged = _route.HasValue && _route != status.AccountRouteVersion;
        var previous = Mode;
        _route = status.AccountRouteVersion;
        Mode = status.Mode;

        if (routeChanged) modules.Account.TryRun("account.route", account);
        if (previous == status.Mode) return;
        if (previous == OnlineMode.Offline)
            modules.Account.TryRun("account.scout.reconnect", reconnect);
        modules.Account.TryRun("account.presence", presence);
        modules.Connection.TryRun("connection.warning", warning);
    }
}

internal sealed class OnlineRecheck(Func<OnlineStatusSnapshot> read, Func<CancellationToken> session,
    Action<bool> offline, Func<bool, bool> begin, Func<CancellationToken, Task> probe)
{
    internal bool Busy { get; private set; }
    internal bool StayOffline()
    {
        if (Busy || read().Mode != OnlineMode.Offline) return false;
        offline(true);
        return true;
    }

    internal async Task RunAsync(ModuleManager modules, bool manual, Action refresh, Action preferences, Func<Task> presence)
    {
        if (Busy || modules.Stopping || (!manual && !begin(false))) return;
        Busy = true;
        try
        {
            modules.Connection.TryRun("network.busy", refresh);
            if (modules.Stopping) return;
            if (manual)
            {
                if (read().ManualOffline) offline(false);
                begin(true);
            }
            var network = session();
            bool Active() => !modules.Stopping && !network.IsCancellationRequested && network == session()
                && !read().ManualOffline;
            if (!Active()) return;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(network, modules.Token);
            await probe(linked.Token);
            if (!Active() || read().Mode == OnlineMode.Offline) return;
            modules.Account.TryRun("account.reconnect.preferences", preferences);
            if (Active()) await modules.Account.RunAsync("account.reconnect.presence", presence);
        }
        finally
        {
            Busy = false;
            modules.Connection.TryRun("network.idle", refresh);
        }
    }
}
