using System.Globalization;
using LauncherVI.Engine;

namespace LauncherVI;

internal sealed class LaunchMemory(LauncherJob job, LauncherText text, Func<CancellationToken, string?, Task> clean,
    Action<string> warn)
{
    private bool _cleaned;
    private bool _warned;

    internal async Task PrepareAsync(string stageLabel, string nextStageText, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_cleaned)
        {
            await clean(token, nextStageText).ConfigureAwait(true);
            _cleaned = true;
        }
        if (_warned) return;
        var sample = LauncherMemoryCleanup.ReadMemoryHeadroom();
        var level = LauncherMemoryCleanup.EvaluateMemoryHeadroom(sample);
        if (level == MemoryHeadroomLevel.Healthy || sample is not { } mem)
            return;
        string availPhys = LauncherMemoryCleanup.FormatGiB(mem.AvailablePhysicalBytes);
        string availCommit = LauncherMemoryCleanup.FormatGiB(mem.AvailablePageFileBytes);
        string totalPhys = LauncherMemoryCleanup.FormatGiB(mem.TotalPhysicalBytes);
        string formatKey = level == MemoryHeadroomLevel.Critical
            ? "memoryLowCriticalFormat"
            : "memoryLowWarningFormat";
        string detail = string.Format(CultureInfo.CurrentCulture, text.Get(formatKey), availPhys, availCommit);
        job.Log($"[{stageLabel}] {detail}（总物理内存 {totalPhys} GiB）", "warn");
        LauncherLog.Write("launch",
            $"Low memory headroom ({level}) before {stageLabel}: availPhys={availPhys} GiB, availCommit={availCommit} GiB, totalPhys={totalPhys} GiB");
        _warned = true;
        warn(detail);
    }

}
