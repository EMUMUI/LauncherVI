using LauncherVI.Engine;

namespace LauncherVI;

internal static class CustomRepositoryLookup
{
    internal static string Normalize(string input, Func<string, bool> valid)
    {
        input = input.Trim();
        if (Uri.TryCreate(input, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0)
        {
            input = uri.AbsolutePath.Trim('/');
            if (input.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                input = input[..^4];
        }
        return valid(input) ? input : string.Empty;
    }

    internal static async Task<string?> VerifyAsync(PublishedSnapshot<RepositoryCatalog> catalogs,
        string repo, CancellationToken token, Func<CancellationToken, Task<RepositoryCatalog>> fetch)
    {
        token.ThrowIfCancellationRequested();
        var original = catalogs.Current;
        if (original?.Find(repo) is { } known) return known.Repo;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var fetched = await fetch(timeout.Token);
        timeout.Token.ThrowIfCancellationRequested();
        catalogs.TryPublish(original, fetched);
        return catalogs.Current?.Find(repo)?.Repo;
    }
}
