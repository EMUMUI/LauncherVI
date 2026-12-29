namespace LauncherVI;

// A view may stop waiting without cancelling the download another view needs.
internal sealed class RepositoryIcons(
    Func<string, string, CancellationToken, Task<string>> download, CancellationToken lifetime)
{
    private readonly Dictionary<string, Task<string>> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _slots = new(6, 6);

    internal Task<string> LoadAsync(string repo, string logo, CancellationToken token)
    {
        if (token.IsCancellationRequested) return Task.FromCanceled<string>(token);
        lock (_pending)
        {
            if (lifetime.IsCancellationRequested) return Task.FromCanceled<string>(lifetime);
            if (!_pending.TryGetValue(repo, out var task))
                _pending.Add(repo, task = Task.Run(() => DownloadAsync(repo, logo)));
            return task.WaitAsync(token);
        }
    }

    private async Task<string> DownloadAsync(string repo, string logo)
    {
        try
        {
            await _slots.WaitAsync(lifetime).ConfigureAwait(false);
            try
            {
                lifetime.ThrowIfCancellationRequested();
                return await download(repo, logo, lifetime).ConfigureAwait(false);
            }
            finally { _slots.Release(); }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Keep the local symbol on failure. Next refresh can retry.
            return string.Empty;
        }
        finally { lock (_pending) _pending.Remove(repo); }
    }

    internal Task PrefetchAsync(IEnumerable<(string Repo, string Logo)> projects, string selected,
        Action<string> show, CancellationToken token)
    {
        var ordered = projects.Where(p => !string.IsNullOrWhiteSpace(p.Repo))
            .DistinctBy(p => p.Repo, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(p => string.Equals(p.Repo, selected, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return Parallel.ForEachAsync(ordered, new ParallelOptions
        {
            CancellationToken = token, MaxDegreeOfParallelism = 6
        }, async (pair, cancellation) =>
        {
            string path = await LoadAsync(pair.Repo, pair.Logo, cancellation).ConfigureAwait(false);
            if (path.Length > 0 && !cancellation.IsCancellationRequested &&
                string.Equals(pair.Repo, selected, StringComparison.OrdinalIgnoreCase))
                show(path);
        });
    }
}
