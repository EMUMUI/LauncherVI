using LauncherVI.Engine;
using LauncherVI.Updates;

namespace LauncherVI;

internal sealed class UpdateInstall(LauncherPortOperation ports, Func<bool> current, Func<bool> playing,
    Action<bool> setHandoff, Action starting)
{
    internal enum Result { Stale, Busy, Started }

    internal async Task<Result> InstallAsync(UpdateRelease release, string staging, string package,
        bool reused, string installedVersion, Action validateLocation, CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested || !current()) return Result.Stale;
            validateLocation();
            return await RunAsync(() => Task.Run(() => UpdateHelperLauncher.PrepareAsync(release, package,
                installedVersion, token, relaunchAfterUpdate: true), token),
                prepared => prepared.Start().Dispose(), token);
        }
        finally
        {
            if (!reused) UpdatePackageCleanup.Release(staging, package);
        }
    }

    internal async Task<Result> RunAsync<T>(Func<Task<T>> prepare, Action<T> start, CancellationToken token)
        where T : IDisposable
    {
        using var prepared = await prepare();
        if (token.IsCancellationRequested || !current()) return Result.Stale;
        using var lease = ports.TryEnter();
        if (lease is null || playing()) return Result.Busy;

        bool started = false;
        try
        {
            setHandoff(true);
            starting();
            token.ThrowIfCancellationRequested();
            if (!current()) return Result.Stale;
            if (playing()) return Result.Busy;
            start(prepared);
            started = true;
            return Result.Started;
        }
        finally
        {
            if (!started) setHandoff(false);
        }
    }
}
