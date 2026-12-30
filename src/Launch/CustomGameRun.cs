using System.Diagnostics;
using LauncherVI.Engine;

namespace LauncherVI;

internal static class CustomGameRun
{
    internal static async Task<(Process Game, int? Exit, string? Error)> StartAsync(
        LaunchPlan plan, LaunchSessions.Attempt attempt, LarpSafeMode.Choice mode,
        LauncherLarpLaunch.Output? output, bool autoLmb, bool console,
        Action<string> progress, Action safeMode, Action refreshStop, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (output != null)
        {
            var game = LauncherExe.StartTracked(plan.Exe, plan.Args, plan.Workdir,
                LarpSafeMode.EnvironmentFor(plan, mode), line =>
                {
                    if (LarpSafeMode.IsBanner(line)) safeMode();
                    output.Observe(line);
                    progress(line);
                    LauncherLog.WriteGameOutput("larp", line);
                }, console);
            attempt.AttachGame(game, game.Id);
            return (game, null, null);
        }

        var tail = new ScriptOutput();
        var process = LauncherExe.StartTracked(plan.Exe, plan.Args, plan.Workdir, plan.Env, line =>
        {
            LauncherLog.WriteGameOutput("repo", line);
            if (autoLmb) progress(line);
            tail.Observe(line);
        }, console, CustomLaunch.IsConsoleHost(plan.Exe) ? CustomLaunch.ConsoleOutputEncoding() : null);
        attempt.AttachGame(process, process.Id, deferStarted: true);
        refreshStop();
        var exit = await CustomLaunch.ExitCodeSoonAsync(process, TimeSpan.FromSeconds(2), token);
        token.ThrowIfCancellationRequested();
        var error = tail.Error(plan.Exe, exit);
        if (error == null) attempt.ReportStarted(process.Id);
        return (process, exit, error);
    }
}
