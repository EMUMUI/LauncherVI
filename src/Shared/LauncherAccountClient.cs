using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LauncherVI;

internal sealed record LauncherAccount(string Username, string Nickname, string Avatar, string[] RankTags)
{
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long Uid { get; init; }
    public LauncherDanmakuStyle? DanmakuStyle { get; init; }
}

internal sealed record LauncherAccountPreferencesResponse(string[] Colors, string[] RankTags, string[]? Bundles, LauncherAccountPreferences Preferences);
internal sealed record LauncherAccountPreferences(string Color, string[]? RankTags);
internal sealed record LauncherPreferenceSaveResponse(LauncherAccountPreferences Preferences, LauncherDanmakuStyle DanmakuStyle);

internal sealed record LauncherDanmakuStyle(string Id, string Accent, bool Limited)
{
    internal string? LabelKey => Id switch
    {
        "default" => "styleDefault", "mint" => "styleMint", "sky" => "styleSky", "rose" => "styleRose",
        "lemon" => "styleLemon", "star-scout" => "styleStarScout", "owner-red" => "styleRed",
        "admin-teal" => "styleAdminBlue", "moderator-teal" => "styleModeratorViolet", "hatsune-green" => "styleMiku",
        "gold" => "styleGold", "orange" => "styleOrange", "kotori-red" => "styleKotoriRed",
        "vice-city-pink" => "styleViceCityPink", _ => null
    };

    internal bool IsValid => LabelKey is not null && LauncherPalette.TryParseColor(Accent, out _) &&
        (Id != "vice-city-pink" || Limited && Accent.Equals("#F4A1C0", StringComparison.OrdinalIgnoreCase));
}

internal sealed class LauncherAuthorizationDeniedException : Exception { }
internal sealed class LauncherAuthorizationFailedException : Exception { }
internal sealed class LauncherAuthorizationUnavailableException : Exception { }


public sealed record LauncherPreferenceOption(string Id, string Label);
internal sealed class LauncherAccountPreferenceSelection(string color, string[]? rankTags) : EventArgs
{
    internal string Color { get; } = color;
    internal string[]? RankTags { get; } = rankTags;
}

internal static class LauncherPreferenceLabels
{
    internal static string Color(string id) => id switch
    {
        "default" => "styleDefault", "mint" => "styleMint", "sky" => "styleSky", "rose" => "styleRose",
        "lemon" => "styleLemon", "star-scout" => "styleStarScout", "owner-red" => "styleRed",
        "admin-teal" => "styleAdminBlue", "moderator-teal" => "styleModeratorViolet", "hatsune-green" => "styleMiku",
        "gold" => "styleGold", "orange" => "styleOrange", "kotori-red" => "styleKotoriRed", "vice-city-pink" => "styleViceCityPink", _ => "styleUnavailable"
    };
    internal static bool IsTitle(string id) => Title(id) != "accountNoRank";

    internal static string Title(string id) => id switch
    {
        "owner" => "rankOwner", "admin" => "rankAdmin", "moderator" => "rankModerator", "sponsor" => "rankSponsor",
        "star-scout" => "rankStarScout", "vice-city" => "rankViceCity", _ => "accountNoRank"
    };
    internal static string? Bundle(string id) => id switch
    {
        "star-scout" => "bundleStarScout", "vice-city" => "bundleViceCity", _ => null
    };
}

internal static class LauncherAccountClient
{
    private const string CallbackPath = "/launcher/callback";
    private const int MaxRequestBytes = 8192;
    private static string? _accessToken;
    private static readonly Regex AuthorizationValue = new(@"\A[A-Za-z0-9_-]{43}\z", RegexOptions.CultureInvariant);

    internal static bool CanEditPreferences => Volatile.Read(ref _accessToken) is not null;

    internal static async Task<LauncherAccount> SignInAsync(string language, string returnText, string returnLinkText, CancellationToken cancellation,
        Action<Uri> authorizationPageReady)
    {
        var origin = LauncherData.ServiceOrigin("LAUNCHER_AUTH_ORIGIN", "https://console.vi.ramirinko.top");
        await EnsureAuthorizationEndpointAsync(origin, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(backlog: 4);
        var authority = $"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        var redirectUri = $"http://{authority}{CallbackPath}";
        var url = new Uri(origin, $"/launcher/authorize?redirect_uri={Uri.EscapeDataString(redirectUri)}" +
            $"&state={state}&code_challenge={challenge}&lang={Uri.EscapeDataString(language)}");
        // Bind the loopback listener before the desktop shows the URL or launches the browser.
        authorizationPageReady(url);

        string code;
        try
        {
            code = await WaitForBrowserAsync(listener, authority, state, returnText, returnLinkText, language, cancellation).ConfigureAwait(false);
        }
        finally
        {
            listener.Stop();
        }

        using var exchange = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "/api/launcher/auth/token"))
        {
            Content = JsonContent.Create(new { code, codeVerifier = verifier, redirectUri })
        };
        using var tokenTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        tokenTimeout.CancelAfter(TimeSpan.FromSeconds(12));
        byte[] bytes;
        try
        {
            bytes = await LauncherData.RequestAsync(exchange, 112 * 1024, tokenTimeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new TimeoutException("The website did not finish the code exchange.");
        }
        var exchangeResult = JsonSerializer.Deserialize<ProfileResponse>(bytes, LauncherData.Json);
        var account = exchangeResult?.Profile;
        // The deployed profile-only exchange predates the optional preferences API.
        if (exchangeResult is null || (exchangeResult.AccessToken is { } token &&
            (string.IsNullOrWhiteSpace(token) || token.Length > 64)))
            throw new InvalidDataException("Invalid launcher authorization response.");
        if (account is null || string.IsNullOrWhiteSpace(account.Username) || account.Username.Length > 80 ||
            account.Nickname is null || account.Nickname.Length > 128 || account.Uid <= 0 ||
            account.RankTags is not { Length: <= 6 })
            throw new InvalidDataException("Invalid launcher account profile.");
        cancellation.ThrowIfCancellationRequested();
        Volatile.Write(ref _accessToken, exchangeResult.AccessToken);
        // 关掉启动器不再等于退出登录：把令牌与资料存下来，下次启动直接续用。
        var signedIn = account.DanmakuStyle is { IsValid: true } ? account : account with { DanmakuStyle = null };
        LauncherAccountSession.Save(exchangeResult.AccessToken, signedIn);
        return signedIn;
    }

    internal static async Task<Uri> GetPersonalCenterUriAsync(string language, CancellationToken cancellation)
    {
        var origin = LauncherData.ServiceOrigin("LAUNCHER_AUTH_ORIGIN", "https://console.vi.ramirinko.top");
        var fallback = new Uri(origin, "/admin/#/account/profile");
        if (!CanEditPreferences)
            return fallback;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var request = AuthorizedRequest(HttpMethod.Post, "/api/launcher/auth/browser-ticket");
            request.Content = JsonContent.Create(new { lang = language });
            byte[] payload = await LauncherData.RequestAsync(request, 1024, timeout.Token).ConfigureAwait(false);
            var result = JsonSerializer.Deserialize<BrowserTicketResponse>(payload, LauncherData.Json);
            if (result?.Ticket is { } ticket && AuthorizationValue.IsMatch(ticket))
            {
                // Fixed host and path; only the disposable ticket may cross into the browser (in a fragment, never a query).
                return new Uri(origin, $"/launcher/personal#ticket={ticket}&lang={Uri.EscapeDataString(language)}");
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is LauncherAuthorizationUnavailableException or HttpRequestException or IOException or InvalidDataException or JsonException) { }
        return fallback;
    }


    internal static async Task<LauncherAccountPreferencesResponse> GetPreferencesAsync(CancellationToken cancellation)
    {
        using var request = AuthorizedRequest(HttpMethod.Get, "/api/launcher/preferences");
        using var response = await LauncherData.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<LauncherAccountPreferencesResponse>(LauncherData.Json, cancellation).ConfigureAwait(false);
        if (result is null || result.Colors is not { Length: > 0 and <= 32 } || result.RankTags is not { Length: <= 6 } ||
            result.Bundles is { Length: > 32 } || result.Preferences is null ||
            !result.Colors.Contains(result.Preferences.Color, StringComparer.Ordinal))
            throw new InvalidDataException("Invalid launcher account preferences.");
        // Older services omit this field; future bundle IDs should not prevent
        // saving the existing title and color choices on this client.
        return result with { Bundles = result.Bundles?.Where(id => LauncherPreferenceLabels.Bundle(id) is not null)
            .Distinct(StringComparer.Ordinal).ToArray() };
    }

    internal static async Task<LauncherPreferenceSaveResponse> SavePreferencesAsync(string color, string[]? rankTags, CancellationToken cancellation)
    {
        using var request = AuthorizedRequest(HttpMethod.Put, "/api/launcher/preferences");
        request.Content = JsonContent.Create(new { color, rankTags });
        using var response = await LauncherData.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<LauncherPreferenceSaveResponse>(LauncherData.Json, cancellation).ConfigureAwait(false);
        if (result?.DanmakuStyle is not { IsValid: true }) throw new InvalidDataException("Invalid saved launcher appearance.");
        return result;
    }

    internal static async Task RevokeAsync()
    {
        // 显式退出（或服务端拒绝）才清本地会话；关窗口不再走这里。
        LauncherAccountSession.Clear();
        var token = Interlocked.Exchange(ref _accessToken, null);
        if (token is null) return;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(LauncherData.ServiceOrigin("LAUNCHER_AUTH_ORIGIN", "https://console.vi.ramirinko.top"), "/api/launcher/auth/revoke"));
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var response = await LauncherData.Http.SendAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or InvalidOperationException) { }
    }

    private static HttpRequestMessage AuthorizedRequest(HttpMethod method, string path)
    {
        var token = Volatile.Read(ref _accessToken) ?? throw new LauncherAuthorizationUnavailableException();
        var request = new HttpRequestMessage(method, new Uri(LauncherData.ServiceOrigin("LAUNCHER_AUTH_ORIGIN", "https://console.vi.ramirinko.top"), path));
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static async Task EnsureAuthorizationEndpointAsync(Uri origin, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(origin, "/launcher/authorize.css"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var response = await LauncherData.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new LauncherAuthorizationUnavailableException();
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "text/css")
                throw new LauncherAuthorizationFailedException();
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new TimeoutException("The website did not respond to the authorization availability check.");
        }
    }

    internal static async Task<bool> OpenAuthorizationPageAsync(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        bool secure = uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps;
        bool localDevelopment = uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttp && uri.Host == "127.0.0.1";
        if (!secure && !localDevelopment)
            throw new InvalidOperationException("The authorization page must use HTTPS or the configured loopback development host.");

        return await Windows.System.Launcher.LaunchUriAsync(uri);
    }

    private static async Task<string> WaitForBrowserAsync(TcpListener listener, string authority, string state,
        string returnText, string returnLinkText, string language, CancellationToken cancellation)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(cancellation).ConfigureAwait(false);
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            attempt.CancelAfter(TimeSpan.FromSeconds(2));
            using NetworkStream stream = client.GetStream();

            (bool Valid, string? Code, bool Denied) callback;
            try
            {
                var headers = await ReadHeadersAsync(stream, attempt.Token).ConfigureAwait(false);
                callback = ParseCallback(headers, authority, state);
            }
            catch (IOException) { continue; }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { continue; }

            try
            {
                await ReplyAsync(stream, callback.Valid, callback.Code is not null, returnText, returnLinkText, language, attempt.Token)
                    .ConfigureAwait(false);
            }
            catch (IOException) { /* The browser may close the tab after delivering the callback. */ }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { }

            if (!callback.Valid)
                continue;
            if (callback.Denied)
                throw new LauncherAuthorizationDeniedException();
            if (callback.Code is not null)
                return callback.Code;
            throw new LauncherAuthorizationFailedException();
        }
    }

    private static async Task<string> ReadHeadersAsync(NetworkStream stream, CancellationToken cancellation)
    {
        byte[] buffer = new byte[MaxRequestBytes];
        int total = 0;
        while (total < buffer.Length)
        {
            int count = await stream.ReadAsync(buffer.AsMemory(total), cancellation).ConfigureAwait(false);
            if (count == 0)
                break;
            int end = buffer.AsSpan(0, total += count).IndexOf("\r\n\r\n"u8);
            if (end >= 0)
                return Encoding.ASCII.GetString(buffer, 0, end);
        }
        return "";
    }

    private static (bool Valid, string? Code, bool Denied) ParseCallback(string headers, string authority, string state)
    {
        var lines = headers.Split("\r\n", StringSplitOptions.None);
        const string requestStart = "GET " + CallbackPath + "?";
        const string requestEnd = " HTTP/1.1";
        if (!lines[0].StartsWith(requestStart, StringComparison.Ordinal) ||
            !lines[0].EndsWith(requestEnd, StringComparison.Ordinal))
            return default;

        var host = lines.Skip(1).Where(line => line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (host.Length != 1 || !host[0][5..].Trim().Equals(authority, StringComparison.Ordinal))
            return default;

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in lines[0][requestStart.Length..^requestEnd.Length].Split('&'))
        {
            int separator = pair.IndexOf('=');
            if (separator <= 0 || !parameters.TryAdd(pair[..separator], pair[(separator + 1)..]))
                return default;
        }
        if (parameters.Count != 2 || !parameters.TryGetValue("state", out string? receivedState) ||
            !AuthorizationValue.IsMatch(receivedState) || !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(state), Encoding.ASCII.GetBytes(receivedState)))
            return default;

        if (parameters.TryGetValue("code", out string? code) && AuthorizationValue.IsMatch(code))
            return (true, code, false);
        if (parameters.TryGetValue("error", out string? error) && error is
            "access_denied" or "invalid_request" or "unauthorized_client" or "unsupported_response_type" or
            "invalid_scope" or "server_error" or "temporarily_unavailable")
            return (true, null, error == "access_denied");
        return default;
    }

    private static async Task ReplyAsync(NetworkStream stream, bool valid, bool approved, string returnText,
        string returnLinkText, string language, CancellationToken cancellation)
    {
        string status = valid ? "200 OK" : "400 Bad Request";
        string label = WebUtility.HtmlEncode(valid ? returnText : "Invalid Launcher VI callback.");
        // The scheme only brings the launcher to the foreground. No callback data goes in the link.
        string link = valid ? $"<p><a href=\"{LauncherProtocol.ReturnLink}\">{WebUtility.HtmlEncode(returnLinkText)}</a></p>" : string.Empty;
        string nonce = approved ? Base64Url(RandomNumberGenerator.GetBytes(16)) : string.Empty;
        string script = approved ? $"<script nonce=\"{nonce}\">window.location.replace('{LauncherProtocol.ReturnLink}');</script>" : string.Empty;
        string scriptPolicy = approved ? $"script-src 'nonce-{nonce}'; " : string.Empty;
        byte[] body = Encoding.UTF8.GetBytes($"<!doctype html><html lang=\"{WebUtility.HtmlEncode(language)}\">" +
            $"<meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
            $"<title>Launcher VI</title><p>{label}</p>{link}{script}</html>");
        byte[] header = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\n" +
            $"Content-Length: {body.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\n" +
            $"Content-Security-Policy: default-src 'none'; {scriptPolicy}frame-ancestors 'none'\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, cancellation).ConfigureAwait(false);
        await stream.WriteAsync(body, cancellation).ConfigureAwait(false);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record ProfileResponse(LauncherAccount Profile, string? AccessToken);
    private sealed record BrowserTicketResponse(string? Ticket);

    /// <summary>启动时把上次登录的账号与令牌接回来（没有或解不开就返回 null）。</summary>
    internal static LauncherAccount? RestoreStoredSession()
    {
        var stored = LauncherAccountSession.Load();
        if (stored is null)
            return null;
        if (!string.IsNullOrWhiteSpace(stored.Token))
            Volatile.Write(ref _accessToken, stored.Token);
        return stored.Profile;
    }
}
