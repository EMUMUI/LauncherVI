using LauncherVI.Updates;

namespace LauncherVI;

// Capture the actual query, not a reference to the mutable settings object.
internal readonly record struct UpdateDiscovery(bool Automatic, bool AutoProbe, string PreferredSource,
    Func<string, bool>? RequiredRelease)
{
    internal enum Admission { Skip, Offline, NotConfigured, Check }

    internal static Admission Admit(bool interactive, bool verifyRequired, bool busy, bool requiredDialog,
        bool manual, bool offline, bool configured)
    {
        if (busy || (!verifyRequired && (requiredDialog || (!interactive && manual)))) return Admission.Skip;
        if (offline) return interactive ? Admission.Offline : Admission.Skip;
        if (!configured) return interactive ? Admission.NotConfigured : Admission.Skip;
        return Admission.Check;
    }

    internal Task<UpdateRelease?> CheckAsync(UpdateFeedClient feed, string installedVersion, CancellationToken token) =>
        feed.CheckAsync(installedVersion, AutoProbe, PreferredSource, token, RequiredRelease);

    // A filtered query may return null simply because all versions were rejected by an
    // advisory. After withdrawal it cannot establish that the installed version is current.
    internal bool StillApplies(bool manual, bool autoProbe, string preferredSource, bool hasAdvisory) =>
        !(Automatic && manual) && AutoProbe == autoProbe &&
        (AutoProbe || string.Equals(PreferredSource, preferredSource, StringComparison.OrdinalIgnoreCase)) &&
        (RequiredRelease is null || hasAdvisory);

    internal static (bool Blocked, string? ClearedVersion) CheckRollback(string version)
    {
        if (UpdateWatchdog.TryGetCurrentInstallDirectory() is not { } directory) return default;
        var state = UpdateWatchdog.TryReadRollbackState(directory);
        bool blocked = UpdateWatchdog.ShouldSuppressAutoUpdate(state, version, out bool clear);
        if (clear && UpdateWatchdog.TryClearRollbackState(directory))
            return (blocked, state?.BlockedVersion);
        return (blocked, null);
    }
}
