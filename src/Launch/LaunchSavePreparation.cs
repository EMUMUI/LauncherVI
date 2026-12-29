using LauncherVI.Engine;

namespace LauncherVI;

internal readonly record struct LaunchSavePreparation(bool ProfileUnavailable, SaveOperationResult? Failure)
{
    internal bool CanSkip => Failure?.FailureOperation is "SaveConflict" or "SaveSourceMissing" or "SaveInvalid";

    internal static LaunchSavePreparation Apply(LauncherSettings settings, string repo,
        Dictionary<string, string> environment, string executable, Func<bool> persist,
        Action<string> log, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string slot = LauncherSaves.ActiveSlotFor(settings, repo);
        string directory;
        int profile = settings.Saves.Profile;
        if (profile > 0)
        {
            string home = LauncherSaves.ProfileHome(LauncherSaves.ProfilesDir, profile);
            if (!LauncherSaves.RouteProfile(environment, home, LauncherVersionContract.PortEnvPrefix(executable)))
                return new(true, null);
            directory = LauncherSaves.ProfileSaves(home);
        }
        else directory = LauncherSaves.ResolveRuntimeSavesDir(environment, LauncherPaths.DataDir);

        token.ThrowIfCancellationRequested();
        var pending = LauncherSaves.ApplyPendingSlot(settings, repo, directory, persist);
        if (pending is { Ok: false }) return new(false, pending);
        if (pending is not null)
            log($"已从选中的来源同步存档：{slot} → {directory}");
        else if (profile == 0)
        {
            token.ThrowIfCancellationRequested();
            if (LauncherSaves.TryMigrateLegacySlot(settings, repo, directory, null))
                log($"已同步存档：{slot} → {directory}");
        }
        return default;
    }
}
