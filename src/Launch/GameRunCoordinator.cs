using System.Diagnostics;
using LauncherVI.Engine;
using LauncherVI.Shared;

namespace LauncherVI;

internal sealed record GameRunRequest(LaunchSessions.Attempt Attempt, LauncherJob Job, string Repo,
    string Version, string PortDirectory, LaunchPlan Plan, LarpSafeMode.Choice Mode, bool NerrNative,
    LauncherLarpLaunch.Output? LarpOutput, LaunchParamsSettings Parameters, bool ShowConsole);

internal sealed record GameRunView(Action SafeMode, Action<string> Progress, Action RefreshStop,
    Func<Process, bool> Abandoned, Func<Process, bool> Current, Func<Task> Dismiss, Action Minimize);

internal sealed record GameRunReporting(Func<bool> Consented, Action<ScoutCaptureFeedback> Feedback,
    Func<Action, bool> Dispatch, Func<BenchmarkTelemetryPayload, Task> Metrics, Func<StarScoutReportHost> StartScout);

internal sealed class GameRunCoordinator(ModuleLifetime lifetime, LaunchSettingsWrites writes)
{
    internal async Task LaunchAsync(LaunchPlanSelection selected, LaunchStages stages, LauncherJob job,
        string repo, InstalledPort installed, LaunchTrial? trial, LaunchRecovery recovery,
        Func<Task<bool>> save, Func<Task> memory, Func<string, Task<LaunchSessions.Attempt>> begin,
        Action<LaunchSessions.Attempt> registerAttempt, Action<GameRunSampling> registerSampling,
        Func<LaunchSessions.Attempt, (GameRunView View, GameRunReporting Reporting)> bind,
        Func<GameRunRequest, GameRunSampling, FallbackFpsCollector, bool, Task<KnownGoodRun?>?, Task> watch,
        Func<string> missingWindow, CancellationToken token)
    {
        // Applying or skipping a queued save legitimately changes the pending selection.
        // Pin the resulting state through memory preparation, plugin callbacks and Process.Start.
        Func<bool>? unchanged = null;
        var current = selected.Current;
        selected = selected with { Current = () => current() && (unchanged?.Invoke() ?? true) };
        async Task<bool> ApplySaveAsync()
        {
            if (!await save()) return false;
            unchanged = LaunchSavePreparation.TrackSelection(selected.Prepared.Settings, repo);
            return true;
        }
        var handoff = await selected.HandoffAsync(stages, job, repo, installed, trial, recovery,
            ApplySaveAsync, memory, begin, registerAttempt, token);
        if (handoff is not { } ready) return;
        var run = ready.Run;
        var (view, reporting) = bind(run.Attempt);
        bool started = await StartAsync(run, selected.Current, view, reporting, registerSampling,
            (owner, fps, observation) => watch(run, owner, fps,
                observation == StartupWindowObservation.ExitedBeforeWindow,
                observation == StartupWindowObservation.Seen ? ready.Capture : null), token);
        if (!started) throw new System.IO.IOException(missingWindow());
    }

    private async Task<bool> StartAsync(GameRunRequest request, Func<bool> current, GameRunView view, GameRunReporting reporting,
        Action<GameRunSampling> register, Func<GameRunSampling, FallbackFpsCollector, StartupWindowObservation, Task> watch,
        CancellationToken token)
    {
        var (attempt, job, repo, runVersion, runPortDir, plan, mode, nerrNative, larpOutput, activeParams, showConsole) = request;
        PreparedLaunch.LogPlan(job, plan);
        // 日志模式：输出照样回显到这里，同时多开一个命令行窗口显示同一份内容。
        if (showConsole)
            job.Log("日志模式：命令行窗口已打开，输出会同时显示在那里");
        var benchmarkFpsObserver = new FallbackFpsCollector();
        // stdout may arrive synchronously before TrackGameRunAsync installs the real gate.
        benchmarkFpsObserver.AttachActivityGate(static () => false);

        var windowObservation = StartupWindowObservation.Unknown;
        var run = new GameRunSampling(attempt, lifetime, owner => watch(owner, benchmarkFpsObserver, windowObservation));
        register(run);
        Process StartProcess() => LauncherExe.StartTracked(plan.Exe, plan.Args, plan.Workdir,
            LarpSafeMode.EnvironmentFor(plan, mode),
            line =>
            {
                if (larpOutput is not null && LarpSafeMode.IsBanner(line))
                    view.SafeMode();
                larpOutput?.Observe(line);
                if (reporting.Consented()) benchmarkFpsObserver.ObserveText(line);
                job.LogGameOutput(line);
                // 游戏自己在启动阶段也会打进度（着色器缓存、管线预热），一起塞进加载动画。
                view.Progress(line);
            }, showConsole);
        Task<Process?> ObserveChildAsync(Process wrapper, CancellationToken cancellation)
        {
            lifetime.TryRun("launch.wrapper-stop", view.RefreshStop);
            return GameWindowObserver.ObserveNerrGameAsync(wrapper, runPortDir, cancellation);
        }
        var started = await GameProcessHandoff.StartAsync(attempt, StartProcess,
            nerrNative ? ObserveChildAsync : null,
            view.Abandoned,
            token, TimeProvider.System, current);
        if (started is not { } game) return false;
        var (startedProcess, runStartedAt) = game;
        if (nerrNative) job.Log("已识别 Nerr Native 游戏窗口。");
        // 采样与退出观察共用同一次启动的版本和结局，准备任务取消不代表游戏已退出。
        var sampler = LauncherBenchmarkCollector.TrackGameRunAsync(
            startedProcess,
            repo,
            runVersion,
            LauncherLaunch.DescribeArgv(plan.Args),
            reporting.Consented,
            lifetime.Token,
            benchmarkFpsObserver,
            plan.Env,
            activeParams,
            runStartedAt,
            run.Outcome,
            reporting.Feedback, payload => run.QueueMetricsAsync(reporting.Dispatch, () => reporting.Metrics(payload)),
            reporting.StartScout);
        _ = run.ObserveSamplerAsync(sampler);
        lifetime.TryRun("launch.stop-button", view.RefreshStop);
        lifetime.TryRun("launch.statistics", () =>
        {
            if (!writes.TryRecordLaunch())
                LauncherLog.Write("launch", "游戏已启动，本次启动统计未保存。");
        });
        _ = lifetime.RunAsync("launch.telemetry", () =>
            LauncherTelemetryClient.ReportGameLaunchAsync(repo, LauncherBuildInfo.DisplayVersion, lifetime.Token));
        job.SetProgress(100, "started", plan.Exe);
        job.Finish();
        windowObservation = await GameWindowObserver.ObserveStartupWindowAsync(startedProcess, token);
        token.ThrowIfCancellationRequested();
        if (reporting.Consented()) benchmarkFpsObserver.StartupWindow = windowObservation;
        if (!view.Current(startedProcess)) return true;
        await run.CompleteStartupAsync(windowObservation == StartupWindowObservation.ExitedBeforeWindow,
            () => !view.Abandoned(startedProcess) && view.Current(startedProcess) && LauncherProcess.IsRunningNoPump(startedProcess),
            () => writes.RecordLaunchedDirectory(repo, runPortDir), view.Dismiss, view.Minimize, token);
        return true;
    }
}
