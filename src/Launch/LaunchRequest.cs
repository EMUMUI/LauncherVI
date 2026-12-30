using LauncherVI.Engine;

namespace LauncherVI;

internal enum LaunchRequestResult { Completed, Busy, SelectRepository, SelectionChanged, AlreadyRunning }

internal sealed record LaunchRequest(string Repo, string Version, LaunchTrial? Trial, bool OneClick, string? InstallAction)
{
    internal static string? Deployment(InstalledPort? installed, string wanted) =>
        installed is null ? "launchDeployNow" :
        wanted.Length > 0 && !LauncherRepositoryInstall.Same(installed.Version, wanted) ? "launchSwitchVersion" : null;

    internal static async Task<LaunchRequestResult> RunAsync(LauncherPortOperation ports, LaunchSelection selection,
        LauncherSettings settings, LaunchTrial? trial, Func<bool> running, Func<LaunchRequest, Task> launch)
    {
        using var lease = ports.TryEnter();
        if (lease is null) return LaunchRequestResult.Busy;
        if (selection.Repo is not { Length: > 0 } repo) return LaunchRequestResult.SelectRepository;

        var installed = settings.FindInstalled(repo);
        var version = selection.Version;
        if (trial != null)
        {
            if (!trial.Matches(installed) ||
                (version.Length > 0 && !LauncherRepositoryInstall.Same(version, trial.Version)))
                return LaunchRequestResult.SelectionChanged;
            version = trial.Version;
        }
        if (settings.Launch.SingleInstance && running()) return LaunchRequestResult.AlreadyRunning;

        await launch(new(repo, version, trial, settings.Launch.OneClickLaunch, Deployment(installed, version)));
        return LaunchRequestResult.Completed;
    }
}
