using System.Diagnostics;
using System.Globalization;
using System.IO;
using LauncherVI.Engine;
using LauncherVI.Plugins;
using LauncherVI.Shared;

namespace LauncherVI;

internal static class LaunchCrashDiagnostics
{
    internal static LauncherNativeFault? NativeFault(GameExitObservation exit) =>
        exit is { PublicProcessId: int id, Executable: string name, Ended: DateTimeOffset ended }
            ? new LauncherNativeFault(id, exit.StartedUtc, ended.UtcDateTime, exit.Code, name) : null;

    internal static string BuildTelemetryCrashSummary(
        int exitCode,
        LauncherLarpLaunch.Failure larpFailures,
        string? lastPipelineHash,
        string? gameCrashException,
        string? victoryError,
        string? portLogReport,
        string? observedErrorLine)
    {
        var parts = new List<string>(2);
        if (larpFailures != LauncherLarpLaunch.Failure.None)
        {
            if (larpFailures.HasFlag(LauncherLarpLaunch.Failure.DriverCapability)) parts.Add("Larp:DriverCapability");
            else if (larpFailures.HasFlag(LauncherLarpLaunch.Failure.CommitExhausted)) parts.Add("Larp:CommitExhausted");
            else if (larpFailures.HasFlag(LauncherLarpLaunch.Failure.OutOfMemory)) parts.Add("Larp:OutOfMemory");
            else if (larpFailures.HasFlag(LauncherLarpLaunch.Failure.DeviceLost)) parts.Add("Larp:DeviceLost");
            if (!string.IsNullOrWhiteSpace(lastPipelineHash))
                parts.Add($"pipeline={lastPipelineHash.Trim()}");
        }

        string? primary = FirstNonEmptyLine(gameCrashException)
            ?? FirstNonEmptyLine(victoryError)
            ?? FirstNonEmptyLine(portLogReport)
            ?? FirstNonEmptyLine(observedErrorLine);
        if (!string.IsNullOrWhiteSpace(primary))
            parts.Add(primary);

        if (parts.Count == 0)
            return $"Process exited with code 0x{exitCode:X8} ({exitCode})";

        return LauncherBenchmarkCollector.SanitizeErrorSummary(string.Join(" | ", parts));
    }

    internal static string? FirstNonEmptyLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        foreach (string line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0)
                return trimmed;
        }
        return null;
    }

    internal static string BuildCrashDiagnosticReport(LauncherSettings settings, string repo, int exitCode, string summary, LaunchPlan? plan)
    {
        var recentLines = LauncherLog.ReadSessions(50, 24576).Current.Lines;
        string gpuSummary = LauncherGpuInventory.DescribeDetailed(LauncherGpuInventory.Detect());
        string portVersion = settings.FindInstalled(repo)?.Version ?? string.Empty;
        return LauncherDiagnostics.BuildCrashReport(
            LauncherBuildInfo.DisplayVersion,
            repo,
            portVersion,
            exitCode,
            summary,
            plan?.Exe,
            plan?.Args,
            plan?.Env,
            plan?.Notes,
            gpuSummary,
            recentLines,
            settings.GameDir);
    }
}
