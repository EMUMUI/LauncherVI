using System.Diagnostics;
using System.IO;
using LauncherVI.Engine;

namespace LauncherVI;

internal readonly record struct GameExitObservation(int Code, DateTime StartedUtc,
    DateTimeOffset? Ended, double? Seconds, int? PublicProcessId, string? Executable)
{
    internal bool IsStartupFailure(bool beforeWindow) =>
        LaunchExitPolicy.IsStartupFailure(Code, Seconds, beforeWindow, false, null);

    // The session owns the process. Capture all evidence before its release callback disposes it.
    internal static async Task<GameExitObservation?> ReadAsync(Process process, string? publicExecutable,
        CancellationToken token)
    {
        DateTime? start = null;
        try { start = process.StartTime.ToUniversalTime(); }
        catch (Exception error) when (Unavailable(error)) { }
        var evidenceStart = start ?? DateTime.UtcNow.AddMinutes(-30);
        int code;
        try
        {
            await LauncherProcess.WaitForExitOffThreadAsync(process, token).ConfigureAwait(false);
            code = process.ExitCode;
        }
        catch (Exception error) when (error is OperationCanceledException || Unavailable(error))
        {
            return null;
        }
        DateTimeOffset? ended = null;
        double? seconds = null;
        int? publicId = null;
        if (start.HasValue)
        {
            try
            {
                DateTime exit = process.ExitTime.ToUniversalTime();
                ended = new DateTimeOffset(exit);
                seconds = Math.Max(0, (exit - start.Value).TotalSeconds);
                if (code != 0 && publicExecutable is not null)
                    publicId = process.Id;
            }
            catch (Exception error) when (Unavailable(error)) { }
        }
        return new(code, evidenceStart, ended, seconds, publicId, publicId.HasValue ? Path.GetFileName(publicExecutable) : null);
    }

    private static bool Unavailable(Exception error) => error is InvalidOperationException
        or NotSupportedException or System.ComponentModel.Win32Exception;
}
