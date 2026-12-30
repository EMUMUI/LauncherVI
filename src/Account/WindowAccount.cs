using Snapshot = LauncherVI.LauncherSessionState.Snapshot;

namespace LauncherVI;

// Retain only login identity. Renewals replace the token without replacing the login.
internal sealed class WindowAccount(Func<Snapshot> current, Func<Snapshot, string?> token,
    Func<Snapshot, LauncherAccount, string, bool> forget,
    Func<LauncherAccount, Snapshot, CancellationToken, Task<LauncherRenewalOutcome>> renew,
    TimeSpan renewalLead)
{
    private volatile object? _login;
    internal Snapshot? Active
    {
        get
        {
            var live = current();
            return ReferenceEquals(live.Login, _login) ? live : null;
        }
    }

    internal bool Bind(LauncherAccount profile, Snapshot session)
    {
        if (profile.Uid != session.Uid || !session.SameLogin(current())) return false;
        _login = session.Login;
        return true;
    }

    internal void Clear() => _login = null;
    internal long? DisplayedUid(LauncherAccount? profile) =>
        profile != null && Active?.Uid == profile.Uid ? profile.Uid : null;
    internal bool CanEdit => Active?.Token != null;
    internal bool NeedsRenewal => Active is { Token: not null } live &&
        (live.ExpiresAt is not { } expiry || expiry - DateTimeOffset.UtcNow < renewalLead);
    internal string? TokenFor(Snapshot login) => Active is { } live && live.SameLogin(login) ? token(login) : null;
    internal bool Expire(Snapshot expected, LauncherAccount profile) =>
        ReferenceEquals(Active, expected) && forget(expected, profile, "rejected");

    internal AccountRenewal Renewal(Func<LauncherAccount?> profile, Func<bool> offline,
        Action<LauncherAccount, Snapshot, LauncherRenewalOutcome> publish, CancellationToken lifetime) =>
        new(() => Active == null ? null : profile(), current, offline, renew, publish, lifetime, TimeProvider.System);
}
