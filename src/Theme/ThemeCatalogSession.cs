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
    internal LauncherThemePackStore EnsureStore() => Store ??= new LauncherThemePackStore();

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
