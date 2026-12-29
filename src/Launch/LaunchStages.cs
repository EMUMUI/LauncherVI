namespace LauncherVI;

internal enum LaunchStep { Ready, Deployed, Compiled, Aborted, ExtrasCancelled, PathFailed }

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
        FailureStage = "deploy-install";
        deploy |= missing();
        if (!await install(() =>
        {
            if (trial) throw new InvalidOperationException(trialError);
            deploy = true;
        })) return LaunchStep.Aborted;
        token.ThrowIfCancellationRequested();
        if (deploy)
        {
            deployed();
            if (!oneClick && !trial) return LaunchStep.Deployed;
            if (!await pathReady(true)) return LaunchStep.PathFailed;
        }
        FailureStage = "launch-cache";
        if (!await cacheReady()) return LaunchStep.Aborted;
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
}
