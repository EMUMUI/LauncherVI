using LauncherVI.Engine;

namespace LauncherVI;

internal enum GameRetryKind { Larp, SeriesS }

internal sealed record GameExitRetry(GameRetryKind Kind, LaunchPlan Plan)
{
    internal static GameExitRetry? Select(GameExitResult exit, LaunchPlan plan, LauncherLarpLaunch.Output? output,
        GpuAdapter? gpu, bool seriesEnabled, LauncherAdapter? adapter)
    {
        if (!exit.CanRetry) return null;
        int code = exit.Evidence.Code;
        if (output is not null || LauncherLarpLaunch.IsPackage(plan.Exe))
        {
            // A Larp failure that cannot be recovered must not fall through to another strategy.
            if (output is null) return null;
            var recovery = LauncherLarpLaunch.RecoveryPlan(plan, gpu, code, output.Failures, exit.Retried);
            return recovery is null ? null : new(GameRetryKind.Larp, Copy(recovery, recovery.Args));
        }

        if (!seriesEnabled || adapter is null || !LauncherLaunch.SupportsSeriesS(adapter)
            || LauncherLaunch.HasSeriesS(plan.Args, adapter)) return null;
        if (code is not (1 or -1) && !LauncherLaunch.DescribeExitCode(code).IsCrash) return null;
        if (LauncherLaunch.ScanVictoryLog(exit.Evidence.StartedUtc.ToLocalTime(), plan.Workdir) is { Error.Length: > 0 })
            return null;
        return new(GameRetryKind.SeriesS, Copy(plan, LauncherLaunch.WithSeriesS(plan.Args, adapter)));
    }

    // A retry receives fresh plugin contributions. They must not rewrite evidence from the failed run.
    private static LaunchPlan Copy(LaunchPlan plan, List<string> args) => new()
    {
        Exe = plan.Exe,
        Workdir = plan.Workdir,
        Args = args,
        Env = new(plan.Env, plan.Env.Comparer),
        Context = new(plan.Context, plan.Context.Comparer),
        Notes = [.. plan.Notes]
    };
}
