using System.Net.Http;
using System.Text.Json;
using LauncherVI.Engine;

namespace LauncherVI.Updates;

/// <summary>
/// 更新日志取用器。签名清单只带版本号、包名与哈希，说明文字仍然放在 GitHub Release 里，
/// 所以这里按用户配置的连接源去取（GitHub 直连或镜像前缀），取不到就返回 null：
/// 没有日志不该挡住更新本身。
/// </summary>
internal static class UpdateNotesClient
{
    private static readonly JsonDocumentOptions ParseOptions = new() { MaxDepth = 32 };
    private const int MaxNotesChars = 8000;
    private const int MaxReleases = 30;

    /// <summary>取某个版本的 release notes；网络失败 / 没有该 tag 都返回 null。</summary>
    internal static async Task<string?> FetchAsync(string version, string repo, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(repo) || !GithubApi.IsValidRepo(repo))
            return null;

        string url = BuildUrl(repo);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await LauncherHttpAccess.Client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            await using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using JsonDocument document = await JsonDocument.ParseAsync(stream, ParseOptions, timeout.Token)
                .ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return null;

            return PickNotes(document.RootElement, version);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException
                                          or TaskCanceledException or InvalidOperationException
                                          or ArgumentException)
        {
            LauncherLog.Write("update", $"更新日志读取失败：{error.Message}");
            return null;
        }
    }

    /// <summary>tag 去掉前缀 v 后与版本号比对；找不到就退到第一条 draft=false 的 release。</summary>
    private static string? PickNotes(JsonElement releases, string version)
    {
        string? fallback = null;
        int seen = 0;
        foreach (JsonElement release in releases.EnumerateArray())
        {
            if (++seen > MaxReleases)
                break;
            if (release.ValueKind != JsonValueKind.Object)
                continue;
            if (release.TryGetProperty("draft", out JsonElement draft) && draft.ValueKind == JsonValueKind.True)
                continue;

            string tag = release.TryGetProperty("tag_name", out JsonElement tagElement)
                ? tagElement.GetString() ?? string.Empty
                : string.Empty;
            string body = release.TryGetProperty("body", out JsonElement bodyElement)
                ? bodyElement.GetString() ?? string.Empty
                : string.Empty;
            if (body.Trim().Length == 0)
                continue;

            fallback ??= body;
            if (Matches(tag, version))
                return Trim(body);
        }
        return fallback is null ? null : Trim(fallback);
    }

    private static bool Matches(string tag, string version) =>
        string.Equals(tag, version, StringComparison.OrdinalIgnoreCase)
        || string.Equals(tag.TrimStart('v', 'V'), version, StringComparison.OrdinalIgnoreCase);

    private static string Trim(string body)
    {
        string text = body.Replace("\r\n", "\n").Trim();
        return text.Length <= MaxNotesChars ? text : text[..MaxNotesChars] + "…";
    }

    /// <summary>按当前连接源拼 URL：GitHub 直连，或用户选的镜像前缀 + api.github.com。</summary>
    internal static string BuildUrl(string repo)
    {
        var settings = LauncherConnectionRuntime.Settings;
        LauncherConnectionSource source = LauncherConnectionRoutes
            .Resolve(settings, LauncherConnectionRuntime.LastProbeResults).EffectiveSource;
        string prefix = source switch
        {
            LauncherConnectionSource.GhproxyNet => "https://ghproxy.net/",
            LauncherConnectionSource.GhProxyCom => "https://gh-proxy.com/",
            LauncherConnectionSource.Ghfast => "https://ghfast.top/",
            _ => string.Empty,
        };
        return $"{prefix}https://api.github.com/repos/{repo}/releases?per_page={MaxReleases}";
    }
}
