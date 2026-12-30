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
