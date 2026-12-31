using LauncherVI.Engine;

namespace LauncherVI;

internal enum LaunchRequestResult { Blocked, Clearing, Completed, Busy, SelectRepository, SelectionChanged, AlreadyRunning }

internal sealed record LaunchRequest(string Repo, string Version, LaunchTrial? Trial, bool OneClick, string? InstallAction)
{
    internal required IDisposable Operation { get; init; }

    internal static string? Deployment(InstalledPort? installed, string wanted) =>
        installed is null ? "launchDeployNow" :
        wanted.Length > 0 && !LauncherRepositoryInstall.Same(installed.Version, wanted) ? "launchSwitchVersion" : null;

    internal static async Task<LaunchRequestResult> AdmitAsync(LaunchAdmission admission, LauncherPortOperation ports,
        Func<LaunchSelection> selection, Func<LauncherSettings> settings, LaunchTrial? trial,
        Func<bool> blocked, Func<bool> clearing, Func<Task> refresh, Func<bool> running,
        Func<LaunchRequest, Task> launch, CancellationToken token)
    {
        LaunchSelection checkedSelection = default;
        var owner = settings();
        bool Stale() => blocked() || !ReferenceEquals(settings(), owner);
        var decision = await admission.CheckAsync(() => checkedSelection = selection(), Stale, clearing, refresh, token);
        if (decision == LaunchAdmissionResult.Clearing) return LaunchRequestResult.Clearing;
        if (decision != LaunchAdmissionResult.Ready || token.IsCancellationRequested || Stale())
            return LaunchRequestResult.Blocked;
        return await RunAsync(ports, checkedSelection, owner, trial, running, launch);
    }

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

        await launch(new(repo, version, trial, settings.Launch.OneClickLaunch, Deployment(installed, version)) { Operation = lease });
        return LaunchRequestResult.Completed;
    }
}
