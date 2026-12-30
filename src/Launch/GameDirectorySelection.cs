using LauncherVI.Engine;

namespace LauncherVI;

internal sealed class GameDirectorySelection
{
    private int _active;

    internal async Task<(string Path, GameDirectoryProbe Probe)?> ChooseAsync(
        Func<Task<string?>> pick, Func<bool> current, Func<string?, bool> select, CancellationToken token)
    {
        if (Interlocked.Exchange(ref _active, 1) != 0) return null;
        try
        {
            if (token.IsCancellationRequested || !current()) return null;
            string? path = await pick();
            if (path is null || token.IsCancellationRequested || !current()) return null;
            var probe = await Task.Run(() => LauncherGameDirProbe.Inspect(path), token).WaitAsync(token);
            if (token.IsCancellationRequested || !current()) return null;
            if (probe.State == GameDirectoryState.Nested && !select(probe.NestedDirectory)) return null;
            if (probe.State == GameDirectoryState.Ready && !select(path)) return null;
            return (path, probe);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        finally { Volatile.Write(ref _active, 0); }
    }
}
