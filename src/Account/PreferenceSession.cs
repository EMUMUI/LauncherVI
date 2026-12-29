using System.IO;
using System.Net.Http;
using System.Net.Sockets;

namespace LauncherVI;

// The route version tracks entry into and exit from IP-only mode. A domain or routing
// preference can change without advancing it. Cache only the opaque login identity.
internal readonly record struct PreferenceScope(object Login, long Route, CancellationToken Network,
    LauncherSiteSource Source, bool Automatic)
{
    internal static PreferenceScope Capture(LauncherSessionState.Snapshot account, OnlineStatusSnapshot status)
    {
        var site = LauncherConnectionRuntime.SiteRouteDecision;
        return new(account.Login, status.AccountRouteVersion, LauncherOnlineStatus.NetworkToken,
            site.EffectiveSource, site.Automatic);
    }
}

// Pin the initial request, retries and read-back to one login. Renewals keep that identity.
internal readonly record struct PreferenceSession(LauncherSessionState.Snapshot Account, PreferenceScope Scope)
{
    internal bool Current
    {
        get
        {
            var route = LauncherOnlineStatus.Current;
            var active = LauncherAccountClient.CurrentSession;
            return !Scope.Network.IsCancellationRequested && !route.ManualOffline && !route.AccountsDisabled &&
                Account.Token is not null && active.Token is not null && Scope == PreferenceScope.Capture(active, route);
        }
    }

    private void Check(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Current) throw new LauncherAuthorizationUnavailableException();
    }

    internal async Task<(Uri Origin, T Value)> SendAsync<T>(IEnumerable<Uri> origins,
        Func<Uri, Task<T>> send, CancellationToken token)
    {
        Exception? lastError = null;
        foreach (var origin in origins)
        {
            // A late 5xx must not replay a previous PUT on the next account or route.
            Check(token);
            try
            {
                var value = await send(origin).ConfigureAwait(false);
                Check(token);
                return (origin, value);
            }
            catch (HttpRequestException error) when (LauncherAccountClient.IsTransientAuthStatus(error.StatusCode))
            {
                lastError = error;
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is IOException or SocketException or OperationCanceledException)
            {
                lastError = error;
            }
        }
        Check(token);
        throw lastError ?? new HttpRequestException("Account service unavailable.");
    }
}
