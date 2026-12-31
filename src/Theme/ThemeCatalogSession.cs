using System.IO;

namespace LauncherVI;

internal sealed record ThemeInventory(int Version, bool Available, IReadOnlyList<LauncherThemePack> Packs,
    IReadOnlyList<LauncherThemePackIncompatibility> Incompatible)
{
    internal bool Missing(string? id) => Available && !string.IsNullOrEmpty(id) &&
        !Incompatible.Any(pack => pack.Id == id) && !Packs.Any(pack => pack.Id == id);
}

// Each window starts scans on its dispatcher. The store serializes disk access.
internal sealed class ThemeCatalogSession
{
    private int _version;
    internal LauncherThemePackStore? Store { get; private set; }
    private LauncherThemePackStore EnsureStore() => Store ??= new LauncherThemePackStore();

    internal ThemeInventory Current { get; private set; } = new(0, true, [], []);

    internal bool Publish(ThemeInventory snapshot, CancellationToken token)
    {
        if (!IsCurrent(snapshot, token) || snapshot.Version <= Current.Version) return false;
        Current = snapshot;
        return true;
    }

    internal Task<LauncherThemePack> InstallAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var store = EnsureStore();
        return Task.Run(() => store.InstallArchiveAsync(path, token), token);
    }

    internal async Task<string?> RemovePluginThemeAsync(string id, Func<string, bool> busy, CancellationToken token)
    {
        if (!Current.Available || Store is not { } store || string.IsNullOrWhiteSpace(id)) return null;
        id = id.ToLowerInvariant();
        if (busy(id) || Current.Packs.FirstOrDefault(p => p.Id == id) is not { } pack) return null;
        return await store.UninstallAsync(pack, token) ? id : null;
    }

    internal Task<(ThemeRemoval.Status State, int Removed)> RemoveAsync(IReadOnlyList<string> ids,
        Func<bool> open, Func<string, bool> busy, Action<string> forget, Action<Exception> failed, CancellationToken token)
    {
        var snapshot = Current;
        if (!snapshot.Available || Store is not { } store)
            return Task.FromResult((ThemeRemoval.Status.Stale, 0));
        return ThemeRemoval.RunAsync(ids, snapshot.Packs, snapshot.Incompatible, store.Uninstall,
            () => open() && ReferenceEquals(Current, snapshot), busy, forget, failed, token);
    }

    internal bool IsCurrent(ThemeInventory result, CancellationToken token) =>
        !token.IsCancellationRequested && result.Version == _version;

    internal static bool IsStoreError(Exception error) => error is LauncherThemePackStoreException or IOException or
        UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;

    internal Task<ThemeInventory> ScanAsync(CancellationToken token)
    {
        if (token.IsCancellationRequested) return Task.FromCanceled<ThemeInventory>(token);
        int version = ++_version;
        try
        {
            var store = EnsureStore();
            return Task.Run(() =>
            {
                bool available = store.TryLoadInstalled(out var packs, out var incompatible);
                return new ThemeInventory(version, available, packs, incompatible);
            }, token);
        }
        catch (Exception error) when (IsStoreError(error))
        {
            return Task.FromResult(new ThemeInventory(version, false, [], []));
        }
    }
}
