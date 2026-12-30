namespace LauncherVI.Engine;

internal sealed class ShaderMaintenance(Func<LauncherSettings, IReadOnlyList<string>> roots,
    Func<LauncherSettings, string> saves)
{
    private int _active;
    internal bool Active => Volatile.Read(ref _active) != 0;

    internal async Task<bool> RunAsync(string trigger, LauncherSettings settings, Func<bool> busy,
        Func<bool> portBusy, CancellationToken stop)
    {
        if (stop.IsCancellationRequested || !settings.Precompile.AutoPruneCache || busy() ||
            Interlocked.Exchange(ref _active, 1) != 0) return false;
        try
        {
            int limitGb = Math.Clamp(settings.Precompile.AutoPruneMaxGb <= 0 ? 10 : settings.Precompile.AutoPruneMaxGb, 1, 200);
            string[] protect = [LauncherPaths.DataDir, AppContext.BaseDirectory, settings.GameDir,
                settings.EffectivePortsDir, LauncherPaths.SaveRootDir,
                .. (string.IsNullOrWhiteSpace(settings.Ui.SelectedRepo) ? [] : new[] { saves(settings) }),
                .. settings.Installed.Values.Select(port => port.PortDir)];
            var snapshot = new LauncherSettings { ShaderRoot = settings.ShaderRoot };
            foreach (var (repo, port) in settings.Installed)
                snapshot.Installed[repo] = new InstalledPort { Version = port.Version };
            var paths = await Task.Run(() => roots(snapshot), stop);
            if (stop.IsCancellationRequested || busy()) return false;
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stop);
            bool Interrupted() => cancel.IsCancellationRequested || portBusy();
            var pruning = Task.Run(() => LauncherShaderCleanup.PruneOldest(paths, limitGb * 1024L * 1024 * 1024,
                protect, Interrupted), stop);
            try
            {
                while (!pruning.IsCompleted && !cancel.IsCancellationRequested)
                {
                    if (await Task.WhenAny(pruning, Task.Delay(50, stop)) == pruning) break;
                    if (!stop.IsCancellationRequested && busy()) cancel.Cancel();
                }
            }
            finally
            {
                if (!pruning.IsCompleted) cancel.Cancel();
                await pruning;
            }
            var result = await pruning;
            if (result.Files == 0 && result.Failed == 0) return false;
            LauncherLog.Write("precompile",
                $"自动清理旧着色器（{trigger}，上限 {limitGb} GB）：清理 {result.Files} 个文件，释放 {LauncherPaths.FormatBytes(result.FreedBytes)}，剩余 {LauncherPaths.FormatBytes(result.RemainingBytes)}（前 {LauncherPaths.FormatBytes(result.TotalBeforeBytes)}，失败 {result.Failed}）");
            return !stop.IsCancellationRequested;
        }
        finally { Volatile.Write(ref _active, 0); }
    }
}
