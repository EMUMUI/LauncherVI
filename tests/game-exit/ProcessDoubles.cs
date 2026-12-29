using System.Diagnostics;

namespace LauncherVI.Engine;

// The real process waiter is linked. It must never invoke the unrelated command/kill helpers.
internal static class LauncherLog
{
    internal static void Write(string category, string text) => throw new NotSupportedException();
}

internal static class LauncherJob
{
    internal static void KillTree(Process process) => throw new NotSupportedException();
}

// No GPU enumeration, installed ports or user logs. Larp's actual RecoveryPlan and the
// retry selector are linked. Series S receives explicit answers from the engine boundary.
internal sealed record GpuAdapter(string Vendor, int DedicatedMemoryMiB, string Architecture);
internal sealed class PortLaunchProfile { internal object? FindOption(string key) => throw new NotSupportedException(); }
internal static class LauncherGpuInventory { internal static GpuAdapter[] Detect() => throw new NotSupportedException(); }
internal static class LauncherPortRegistry { internal static bool IsLarpFamily(string? repo) => throw new NotSupportedException(); }
internal sealed record LauncherAdapter(bool Supported = true, bool Configured = false);
internal static class LauncherLaunch
{
    internal sealed record Diagnosis(bool IsCrash);
    internal sealed record Evidence(string Error);
    internal static bool SupportsSeriesS(LauncherAdapter adapter) => adapter.Supported;
    internal static bool HasSeriesS(IReadOnlyList<string> args, LauncherAdapter adapter) => adapter.Configured;
    internal static List<string> WithSeriesS(IReadOnlyList<string> args, LauncherAdapter adapter) => [.. args, "--test-retry"];
    internal static Diagnosis DescribeExitCode(int code) => new(code == unchecked((int)0xC0000005));
    internal static Evidence? ScanVictoryLog(DateTime since, string directory)
    {
        if (since != DateTime.UnixEpoch.ToLocalTime()) throw new InvalidOperationException("wrong run time boundary");
        return directory == "fatal" ? new("engine failure") : null;
    }
}
