using LauncherVI.Engine;
using LauncherVI.Plugins;

namespace LauncherVI;

internal sealed class PluginLaunchCoordinator(Func<LauncherPluginHost?> getHost, GameSettingsSession game)
{
    private readonly PluginLaunchHandoff _handoff = new();
    private LaunchSessions? _sessions;
    internal LaunchSessions Sessions => _sessions ??= new(TimeProvider.System,
        info => NotifyPlugin(() => getHost()?.NotifyLaunching(info)),
        info => NotifyPlugin(() => getHost()?.NotifyStarted(info)),
        exit => NotifyPlugin(() => getHost()?.NotifyExited(exit)),
        change => NotifyPlugin(() => getHost()?.NotifyProcess(change))) { Game = game };


    private static void NotifyPlugin(Action notify)
    {
        PluginCallbacks.Run(notify, error => LauncherLog.Write("plugins", $"启动会话通知失败：{error.Message}"));
    }

    internal async Task<LaunchSessions.Attempt> BeginAsync(LaunchPlan plan, string repositoryId,
        string repositoryVersion, Action<string>? log, bool recovery, GpuAdapter? recoveryGpu, Action pending, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Sessions.ClosePlugin();
        var host = getHost();
        if (host is not null)
        {
            try
            {
                foreach (string note in await host.ApplyModsAsync(plan, repositoryId, repositoryId, repositoryVersion, token))
                    log?.Invoke(note);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) { NotifyPlugin(() => LauncherLog.Write("plugins", $"应用插件配置失败：{error.Message}")); }
        }

        token.ThrowIfCancellationRequested();
        if (recovery)
            LauncherLarpLaunch.ApplyRecoveryLimits(plan, recoveryGpu);

        var attempt = Sessions.Begin(new LaunchSessionInfo
        {
            RepositoryId = repositoryId,
            Executable = plan.Exe,
            Arguments = plan.Args.ToArray(),
            WorkingDirectory = plan.Workdir,
            Environment = new Dictionary<string, string>(plan.Env, StringComparer.Ordinal),
        }, recovery);

        try
        {
            var observers = host?.Plugins.Where(p => p.Enabled)
                .Select(p => p.LaunchNotifications?.Handoff).OfType<ILaunchHandoffObserver>().ToArray();
            if (observers is { Length: > 0 } && !await _handoff.ReleaseAsync(observers, cancellation: token)
                && attempt.IsVisible && !token.IsCancellationRequested)
            {
                log?.Invoke("插件未确认释放离线资源，游戏将继续启动。");
                if (attempt.IsVisible && !token.IsCancellationRequested) pending();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            NotifyPlugin(() => LauncherLog.Write("plugins", $"启动通知失败：{error.Message}"));
        }
        // The caller cannot own the attempt until BeginAsync returns.
        if (token.IsCancellationRequested)
        {
            attempt.AbortPreparation();
            token.ThrowIfCancellationRequested();
        }
        return attempt;
    }
}
