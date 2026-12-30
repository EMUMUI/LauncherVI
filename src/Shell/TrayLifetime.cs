using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using LauncherVI.Engine;

namespace LauncherVI;

internal sealed class TrayLifetime
{
    private int _generation;
    private int _closed;

    internal void Restore() => Interlocked.Increment(ref _generation);

    internal void Close(ModuleLifetime owner, Action stopTimer, IDisposable? menu, IDisposable? icon)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        Restore();
        owner.Cleanup("tray.timer", stopTimer);
        if (menu != null) owner.Cleanup("tray.menu", menu.Dispose);
        if (icon != null) owner.Cleanup("tray.icon", icon.Dispose);
    }

    internal Task ReleaseAsync(CancellationToken token, Action? collect = null, Action<nint>? trim = null)
    {
        int generation = Interlocked.Increment(ref _generation);
        bool Current() => !token.IsCancellationRequested && Volatile.Read(ref _closed) == 0 &&
            Volatile.Read(ref _generation) == generation;
        if (!Current()) return Task.CompletedTask;
        return Task.Run(() =>
        {
            if (!Current()) return;
            using var process = Process.GetCurrentProcess();
            long before = process.WorkingSet64;
            if (collect != null) collect();
            else
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }
            if (!Current()) return;
            if (trim != null) trim(process.Handle);
            else EmptyWorkingSet(process.Handle);
            process.Refresh();
            LauncherLog.Write("tray", $"托盘释放界面内存：工作集 {before / 1048576d:0.0} MB → {process.WorkingSet64 / 1048576d:0.0} MB");
        }, token);
    }

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(nint process);
}
