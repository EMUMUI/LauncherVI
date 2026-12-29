namespace LauncherVI;

internal enum LaunchStep { Ready, Deployed, Compiled, Aborted, ExtrasCancelled, PathFailed, OpenFullSettings, AskAi }

internal enum PortProfileFirstLaunchAction { SaveAndLaunch, OpenFullSettings, AskAi, SkipAndLaunch }

// One run owns the stage and the decision to stop between deployment, compilation and launch.
internal sealed class LaunchStages(bool oneClick, bool trial, bool deploy, string trialError)
{
    internal string FailureStage { get; set; } = "launch-preflight";

    internal async Task<LaunchStep> PrepareAsync(
        Func<bool> missing, Func<bool, Task<bool>> pathReady, Func<Action, Task<bool>> install,
        Action deployed, Func<Task<bool>> cacheReady, Func<Task<bool>> extrasReady,
        Func<Task<(PrecompileOutcome Outcome, bool Translated)>> compile, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!deploy && !await pathReady(false)) return LaunchStep.PathFailed;
        token.ThrowIfCancellationRequested();
        FailureStage = "deploy-install";
        deploy |= missing();
        if (trial && deploy) throw new InvalidOperationException(trialError);
        if (!await install(() =>
        {
            if (trial) throw new InvalidOperationException(trialError);
            deploy = true;
        })) return LaunchStep.Aborted;
        token.ThrowIfCancellationRequested();
        if (deploy)
        {
            deployed();
            token.ThrowIfCancellationRequested();
            if (!oneClick && !trial) return LaunchStep.Deployed;
            if (!await pathReady(true)) return LaunchStep.PathFailed;
        }
        token.ThrowIfCancellationRequested();
        FailureStage = "launch-cache";
        if (!await cacheReady()) return LaunchStep.Aborted;
        token.ThrowIfCancellationRequested();
        FailureStage = "launch-plan";
        if (!await extrasReady()) return LaunchStep.ExtrasCancelled;
        token.ThrowIfCancellationRequested();
        FailureStage = "precompile";
        var (outcome, translated) = await compile();
        if (outcome == PrecompileOutcome.Aborted) return LaunchStep.Aborted;
        token.ThrowIfCancellationRequested();
        if (outcome == PrecompileOutcome.Succeeded && !translated && !oneClick && !trial)
            return LaunchStep.Compiled;
        FailureStage = "launch-plan";
        return LaunchStep.Ready;
    }

    // A trial must not prompt for (or persist) a new profile. Only work that may have
    // changed dependencies or the selected contract requires a second extras check.
    internal async Task<LaunchStep> ConfirmProfileAsync(bool compiled,
        Func<Task<PortProfileFirstLaunchAction>>? prompt, Func<bool> contractChanged,
        Func<Task<bool>> checkExtras, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool prompted = false;
        if (!trial && prompt is not null)
        {
            prompted = true;
            var action = await prompt();
            token.ThrowIfCancellationRequested();
            if (action == PortProfileFirstLaunchAction.OpenFullSettings) return LaunchStep.OpenFullSettings;
            if (action == PortProfileFirstLaunchAction.AskAi) return LaunchStep.AskAi;
        }
        if ((compiled || prompted || contractChanged()) && !await checkExtras())
            return LaunchStep.ExtrasCancelled;
        token.ThrowIfCancellationRequested();
        return LaunchStep.Ready;
    }
}
