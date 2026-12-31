using LauncherVI.Engine;

namespace LauncherVI;

public sealed partial class MainWindow
{
    private Task<bool> RestartGameAsync(GameExitRetry retry, string repo, GpuAdapter? gpu, string? runPortDir,
        string? runVersion, RepositoryVersion? runContract, CloudBackupSession? cloud)
    {
        int generation = _preparation.Generation;
        var lifetime = _modules.GameLaunch;
        var plan = retry.Plan;
        bool larp = retry.Kind == GameRetryKind.Larp;
        var output = larp ? new LauncherLarpLaunch.Output() : null;
        var dispatcher = DispatcherQueue;
        return GameExitRetry.RunAsync(lifetime,
            () => BeginPluginLaunchAsync(plan, repo, string.Empty, note => LauncherLog.Write("plugins", note),
                recovery: larp, recoveryGpu: larp ? gpu : null, token: lifetime.Token),
            () => CanContinueGameExit(generation) && !_preparation.ForceStopped,
            attempt => retry.Start(lifetime, _settingsSession.Current.Ui.LogMode, output,
                () => dispatcher.TryEnqueue(() => ConfirmGameSafeMode(attempt.Settings))),
            () =>
            {
                lifetime.TryRun("game.retry-stop", UpdateForceStopButton);
                SetLaunchHint(_text.Get(larp ? "launchLarpRecovery" : "launchSeriesSRetry"));
            },
            attempt => WatchGameExitAsync(attempt, plan, repo, output, larp ? gpu : null,
                retried: true, runVersion: runVersion, runContract: runContract, runPortDir: runPortDir, cloud: cloud),
            larp ? null : () =>
            {
                if (!_launchWrites.TryRecordLaunch())
                    LauncherLog.Write("launch", "游戏已启动，本次启动统计未保存。");
            },
            error =>
            {
                if (larp) { LauncherLog.Write("launch", $"larp: recovery launch failed: {error.Message}"); return; }
                _operationReports.ReportLaunchFailure("launch-process", error: error, repo: repo, operation: "SeriesS",
                    elapsedSeconds: (DateTime.UtcNow - _preparation.StartedAt)?.TotalSeconds);
                ShowLauncherNotice("game.retry", _text.Get("launchFailedTitle"), error.Message);
                SetLaunchHint(null);
            }, attempt => EnsureStartupWatcher(attempt));
    }
}
