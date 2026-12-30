using LauncherVI.Engine;

namespace LauncherVI;

internal sealed record GraphicsPreview(string Repo, string Version, string Directory, PortLaunchProfile Profile,
    Dictionary<string, string> Changes, List<string> Lines);

internal sealed class GraphicsReview
{
    private int _active;

    internal async Task<string?> RunAsync(bool trial, LauncherPortOperation ports, Func<bool> current, Func<bool> busy,
        Func<Task<GraphicsPreview?>> preview, Func<GraphicsPreview, Task<bool>> confirm,
        Func<GraphicsPreview, bool> save, Func<string, string, IReadOnlyDictionary<string, string>, Task> launch,
        CancellationToken token)
    {
        if (Interlocked.Exchange(ref _active, 1) != 0) return null;
        bool Valid() => !token.IsCancellationRequested && current();
        try
        {
            if (!Valid()) return null;
            if (ports.IsBusy || busy()) return "GraphicsBusy";
            var first = await preview();
            if (!Valid()) return null;
            if (first is null || first.Changes.Count == 0) return trial ? "NoTrialChanges" : "NoGraphicsChanges";
            if (ports.IsBusy || busy()) return "GraphicsBusy";
            if (!await confirm(first) || !Valid()) return null;

            if (busy() || ports.IsBusy) return "GraphicsBusy";
            using var lease = trial ? null : ports.TryEnter();
            if (!trial && lease is null) return "GraphicsBusy";
            var next = await preview();
            if (!Valid()) return null;
            if (busy() || (trial && ports.IsBusy)) return "GraphicsBusy";
            if (next is null || next.Repo != first.Repo || next.Version != first.Version ||
                next.Directory != first.Directory || next.Profile.Id != first.Profile.Id ||
                !next.Lines.SequenceEqual(first.Lines) || !next.Changes.SequenceEqual(first.Changes))
                return "GraphicsChanged";
            if (!trial) return save(next) ? "GraphicsSaved" : "GraphicsFailed";
            await launch(next.Repo, next.Version, next.Changes);
            return null;
        }
        finally { Volatile.Write(ref _active, 0); }
    }
}
