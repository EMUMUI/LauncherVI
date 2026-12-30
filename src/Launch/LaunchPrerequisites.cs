using LauncherVI.Engine;

namespace LauncherVI;

internal sealed class LaunchPrerequisites(LaunchStages stages, WindowSettings access, ShaderPreflight shaders,
    LaunchSettingsWrites writes, Func<string, string, RepositoryVersion?> versionFor)
{
    internal Task<LaunchPreflightFailure?> CheckGameAsync(GamePreflight game, LauncherJob job,
        string repo, string version, LauncherAdapter? adapter, Func<bool> current, CancellationToken token)
    {
        stages.EnsureCurrent(token);
        if (version.Length == 0) version = access.Current.FindInstalled(repo)?.Version ?? "";
        var contract = version.Length == 0 ? null : versionFor(repo, version);
        return game.CheckAsync(job, GamePathRequirements.NeedsGamePath(contract, adapter) == true, token, current);
    }

    internal async Task<LaunchPreflightFailure?> CheckCacheAsync(LauncherJob job, string repo,
        InstalledPort port, Func<string, string> text, Func<string> permissionContext, CancellationToken token)
    {
        stages.EnsureCurrent(token);
        var probe = await shaders.ProbeAsync(job, access.Current, repo, port, token);
        stages.EnsureCurrent(token);
        return probe is { } issue
            ? LaunchPreflightFailure.Cache(issue.Dir, issue.Step.ToString(),
                issue.Step == LauncherPrecompile.CacheProbeStep.Create, issue.Error, text, permissionContext())
            : null;
    }

    internal bool NeedsCompile(string repo, InstalledPort port, LauncherAdapter? adapter)
    {
        var settings = access.Current;
        return settings.Precompile.OnLaunch &&
            ShaderPreflight.SupportsLaunchPrecompile(versionFor(repo, port.Version), adapter, settings, repo, port.Version)
            && !shaders.ShadersReady(settings, repo, port.Version);
    }

    internal async Task<(LaunchStep Step, InstalledPort? Port, RepositoryVersion? Contract)> PrepareAsync(
        LauncherJob job, string repo, string requestedVersion, LauncherAdapter? adapter,
        Func<bool, string, Task<bool>> pathReady, Func<Action, Task<InstalledPort?>> install,
        Action deployed, Func<InstalledPort, Task<bool>> cacheReady, Func<InstalledPort, Task<bool>> extrasReady,
        Func<Task> prepareMemory, Func<LauncherSettings, InstalledPort, Task<PrecompileOutcome>> compile,
        CancellationToken token)
    {
        InstalledPort? installed = null;
        bool compiled = false;
        ShaderPreflight.Check check = default;
        InstalledPort Port() => installed ?? throw new InvalidOperationException("Installation not completed");
        var step = await stages.PrepareAsync(
            missing: () => LaunchRequest.Deployment(access.Current.FindInstalled(repo), requestedVersion) != null,
            pathReady: afterDeploy => pathReady(afterDeploy, afterDeploy ? Port().Version : requestedVersion),
            install: async notify => (installed = await install(notify)) != null,
            deployed: deployed,
            cacheReady: () =>
            {
                check = shaders.BeforeExtras(job, access.Current, Port(), adapter, access, writes);
                return cacheReady(Port());
            },
            extrasReady: () => extrasReady(Port()),
            compile: async () =>
            {
                if (!shaders.AfterExtras(check, job, access.Current, Port(), writes))
                    return (PrecompileOutcome.Skipped, check.Translated);
                compiled = true;
                await prepareMemory();
                stages.EnsureCurrent(token);
                return (await compile(access.Current, Port()), check.Translated);
            }, token);
        if (step != LaunchStep.Ready) return (step, installed, null);

        var port = Port();
        var contract = versionFor(repo, port.Version);
        step = await stages.ConfirmProfileAsync(compiled, null,
            () => !ReferenceEquals(check.Contract, contract), () => extrasReady(port), token,
            () => ReferenceEquals(contract, versionFor(repo, port.Version)));
        return (step, port, contract);
    }
}
