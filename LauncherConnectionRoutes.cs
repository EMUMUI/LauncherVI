using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace LauncherVI;

internal enum LauncherProbeState { Reachable, TimedOut, Unavailable }
internal readonly record struct LauncherProbeResult(LauncherProbeState State, int Milliseconds = 0);
internal sealed record LauncherConnectionRoute(LauncherConnectionSource Source, string Label, Uri ProbeUri);

// The user's saved manual preference and the route resolved for this run are two different values:
// ManualSource only changes when the user picks a source by hand, EffectiveSource is what is in effect
// right now. Never write EffectiveSource back into the saved preference.
internal readonly record struct LauncherRouteDecision(
    LauncherConnectionSource ManualSource,
    LauncherConnectionSource EffectiveSource,
    bool Automatic,
    bool Measured);

internal static class LauncherConnectionRoutes
{
    // A 414-byte public file from our demo repository, pinned to an immutable revision.
    // Validate exact bytes so a mirror's login/error/advertising page cannot win the race.
    private const string Repository = "YunxiRamito/GTA6PC-PortTracker";
    private const string ProbeRevision = "00fac86450620e7fbe2e37e761c78e0bde661602";
    private const string ProbePath = "package.json";
    private const int ProbeLength = 414;
    private static readonly byte[] ProbeDigest = Convert.FromHexString("B585C29B27B36CA214CBFED47FAB6BE846B5BB1F58D504F3DD483933872A3627");
    private const string GitHubRaw = "https://raw.githubusercontent.com/";
    internal static readonly IReadOnlyList<LauncherConnectionRoute> All = Array.AsReadOnly(new[]
    {
        Route(LauncherConnectionSource.GitHub, "GitHub", GitHubRaw),
        Route(LauncherConnectionSource.GhproxyNet, "ghproxy.net", "https://ghproxy.net/" + GitHubRaw),
        Route(LauncherConnectionSource.GhProxyCom, "gh-proxy.com", "https://gh-proxy.com/" + GitHubRaw),
        Route(LauncherConnectionSource.Ghfast, "ghfast.top", "https://ghfast.top/" + GitHubRaw),
        new(LauncherConnectionSource.JsDelivr, "jsDelivr", new Uri($"https://cdn.jsdelivr.net/gh/{Repository}@{ProbeRevision}/{ProbePath}")),
    });

    private static LauncherConnectionRoute Route(LauncherConnectionSource source, string label, string prefix) =>
        new(source, label, new Uri($"{prefix}{Repository}/{ProbeRevision}/{ProbePath}"));

    // Route selection is intentionally not wired into game launch or the signed update feeds.
    internal static LauncherConnectionSource Select(LauncherConnectionSettings settings,
        IReadOnlyDictionary<LauncherConnectionSource, LauncherProbeResult> results) =>
        Resolve(settings, results).EffectiveSource;

    internal static LauncherRouteDecision Resolve(LauncherConnectionSettings settings,
        IReadOnlyDictionary<LauncherConnectionSource, LauncherProbeResult> results)
    {
        if (!settings.AutomaticSource)
            return new(settings.ManualSource, settings.ManualSource, false, false);

        LauncherConnectionSource best = settings.ManualSource;
        int fastest = int.MaxValue;
        foreach (var route in All)
        {
            if (results.TryGetValue(route.Source, out var result) && result.State == LauncherProbeState.Reachable &&
                result.Milliseconds >= 0 && result.Milliseconds < fastest)
            {
                best = route.Source;
                fastest = result.Milliseconds;
            }
        }
        return new(settings.ManualSource, best, true, fastest != int.MaxValue);
    }

    internal static async Task<IReadOnlyDictionary<LauncherConnectionSource, LauncherProbeResult>> ProbeAsync(
        LauncherConnectionSettings settings, CancellationToken cancellation)
    {
        using var client = new HttpClient(LauncherConnectionHttp.CreateHandler(settings, LauncherNetworkScope.Download))
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        return await ProbeAsync(client, TimeSpan.FromSeconds(5), cancellation).ConfigureAwait(false);
    }

    internal static Task<IReadOnlyDictionary<LauncherConnectionSource, LauncherProbeResult>> ProbeAsync(
        HttpClient client, TimeSpan totalTimeout, CancellationToken cancellation) =>
        ProbeAsync(client, All, ProbeLength, ProbeDigest, totalTimeout, cancellation);

    internal static async Task<IReadOnlyDictionary<LauncherConnectionSource, LauncherProbeResult>> ProbeAsync(
        HttpClient client, IReadOnlyList<LauncherConnectionRoute> routes, int expectedLength,
        byte[] expectedDigest, TimeSpan totalTimeout, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(expectedDigest);
        if (routes.Count == 0 || expectedLength is < 1 or > 64 * 1024 || expectedDigest.Length != 32 || totalTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(expectedLength));

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(totalTimeout);
        var responses = await Task.WhenAll(routes.Select(async route => new KeyValuePair<LauncherConnectionSource, LauncherProbeResult>(
            route.Source, await ProbeOneAsync(client, route.ProbeUri, expectedLength, expectedDigest, deadline.Token).ConfigureAwait(false)))).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return responses.ToDictionary();
    }

    private static async Task<LauncherProbeResult> ProbeOneAsync(HttpClient client, Uri uri, int expectedLength,
        byte[] expectedDigest, CancellationToken cancellation)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentEncoding.Count != 0 ||
                response.Content.Headers.ContentLength is long size && size != expectedLength)
                return new(LauncherProbeState.Unavailable);

            await using var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            byte[] buffer = new byte[expectedLength + 1];
            int read = await stream.ReadAtLeastAsync(buffer.AsMemory(), buffer.Length, false, cancellation).ConfigureAwait(false);
            if (read != expectedLength || !SHA256.HashData(buffer.AsSpan(0, read)).AsSpan().SequenceEqual(expectedDigest))
                return new(LauncherProbeState.Unavailable);

            return new(LauncherProbeState.Reachable, Math.Max(1, (int)Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds)));
        }
        catch (OperationCanceledException) { return new(LauncherProbeState.TimedOut); }
        catch (HttpRequestException error) when (cancellation.IsCancellationRequested || error.InnerException is TimeoutException)
        { return new(LauncherProbeState.TimedOut); }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException or NotSupportedException)
        { return new(LauncherProbeState.Unavailable); }
    }
}
