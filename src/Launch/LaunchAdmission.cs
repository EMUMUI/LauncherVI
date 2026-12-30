namespace LauncherVI;

internal readonly record struct LaunchSelection(string? Repo, string Version);
internal enum LaunchAdmissionResult { Blocked, Clearing, Ready }

// UI-thread owner. The shared notice refresh may outlive a launch click.
internal sealed class LaunchAdmission
{
    internal bool Waiting { get; private set; }

    internal async Task<LaunchAdmissionResult> CheckAsync(Func<LaunchSelection> read,
        Func<bool> blocked, Func<bool> clearing, Func<Task> refresh, CancellationToken token,
        int timeoutMs = 3000)
    {
        if (Waiting || token.IsCancellationRequested || blocked()) return LaunchAdmissionResult.Blocked;
        if (clearing()) return LaunchAdmissionResult.Clearing;
        var selection = read();
        if (string.IsNullOrEmpty(selection.Repo)) return LaunchAdmissionResult.Ready;
        Waiting = true;
        try
        {
            await refresh().WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), token);
        }
        catch (TimeoutException) { /* The shared task still owns its result. */ }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return LaunchAdmissionResult.Blocked; }
        finally { Waiting = false; }
        return token.IsCancellationRequested || blocked() || clearing() || selection != read()
            ? LaunchAdmissionResult.Blocked : LaunchAdmissionResult.Ready;
    }
}
