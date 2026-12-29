using System.Diagnostics;
using System.Globalization;
using System.IO;
using LauncherVI.Engine;
using LauncherVI.Plugins;
using LauncherVI.Shared;

namespace LauncherVI;

internal static class GameWindowObserver
{
    // Capture ownership while the parent is still alive. Nerr can leave immediately
    // after showing the game window, before the next poll completes.
    internal static Task<Process?> ObserveNerrGameAsync(Process wrapper, string root, CancellationToken token) =>
        Task.Run<Process?>(async () =>
        {
            Process? pending = null;
            try
            {
                int pid = wrapper.Id;
                long start = wrapper.StartTime.ToUniversalTime().Ticks;
                // First-run preparation can be lengthy. A launcher left idle on its
                // own error screen must not keep our loading overlay open forever.
                var elapsed = Stopwatch.StartNew();
                while (elapsed.Elapsed < TimeSpan.FromMinutes(30))
                {
                    token.ThrowIfCancellationRequested();
                    if (pending is not null)
                    {
                        pending.Refresh();
                        if (pending.HasExited)
                        {
                            pending.Dispose();
                            pending = null;
                        }
                        else if (pending.MainWindowHandle != IntPtr.Zero)
                        {
                            var game = pending;
                            pending = null;
                            return game;
                        }
                    }
                    if (wrapper.HasExited)
                        return null;
                    if (pending is null)
                    {
                        foreach (var child in Process.GetProcessesByName("larp"))
                        {
                            try
                            {
                                if (pending is not null || child.HasExited)
                                    continue;
                                bool owned = ProcessOwnershipProbe.Probe(pid, start, child.Id) == ForegroundOwnership.OwnedChild;
                                if (LauncherNerrNative.IsGameImage(root, owned ? child.MainModule?.FileName : null, owned))
                                    pending = child;
                            }
                            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                            {
                                // The temporary compiler may already have exited.
                            }
                            finally { if (!ReferenceEquals(child, pending)) child.Dispose(); }
                        }
                    }
                    await Task.Delay(350, token).ConfigureAwait(false);
                }
                return null;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return null;
            }
            finally { pending?.Dispose(); }
        }, token);

    /// <summary>等游戏窗口出现（最久 120 秒）；进程先退出就直接返回，交给退出监控处理。</summary>
    internal static Task<StartupWindowObservation> ObserveStartupWindowAsync(Process process, CancellationToken token) =>
        Task.Run(async () =>
        {
            var deadline = DateTime.UtcNow.AddSeconds(120);
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (process.HasExited)
                        return StartupWindowObservation.ExitedBeforeWindow;
                    process.Refresh();
                    if (process.MainWindowHandle != IntPtr.Zero)
                        return StartupWindowObservation.Seen;
                    await Task.Delay(250, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return StartupWindowObservation.Unknown;
                }
                catch (InvalidOperationException)
                {
                    return StartupWindowObservation.Unknown;
                }
            }
            return StartupWindowObservation.Unknown;
        });
}
