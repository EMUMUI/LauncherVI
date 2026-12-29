using System.Net;
using LauncherVI.Engine;

namespace LauncherVI;

internal static partial class PreferenceChecks
{
    private static async Task CheckWritesAsync(Action<bool, string> check)
    {
        const string privateDetail = "private-fixture-account-error";
        static HttpRequestException Failure(HttpStatusCode status) => new(privateDetail, null, status);
        static TaskCompletionSource<LauncherPreferenceSaveResponse> DelayWrite() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        var initialSession = LauncherAccountClient.CurrentSession;
        var initialRoute = LauncherOnlineStatus.Current;
        var initialNetwork = LauncherOnlineStatus.NetworkToken;
        var initialSite = LauncherConnectionRuntime.SiteRouteDecision;
        var read = LauncherAccountClient.Read;
        var write = LauncherAccountClient.Write;
        int reads = 0, saves = 0;
        LauncherAccountClient.Read = _ =>
        {
            reads++;
            return Task.FromResult(new LauncherAccountPreferencesResponse("rose"));
        };
        try
        {
            LauncherAccountClient.CurrentSession = new(5, "fixture", null);
            LauncherOnlineStatus.Current = new(ManualOffline: true);
            LauncherOnlineStatus.NetworkToken = new(canceled: true);
            var card = new Card { Color = "mint" };
            int before = LauncherAccountClient.Writes;
            await card.Request(background: false, save: true);
            check(LauncherAccountClient.Writes == before && !card.Busy && card.Color == "mint" &&
                card.Failure == AccountPreferences.Failure.Save, "explicit offline save reports failure without sending");
            await card.Request(background: false);
            await card.Request(force: true);
            check(reads == 0 && card.Errors == 2 && card.Failure == AccountPreferences.Failure.Load,
                "offline load reports failure while background refresh stays silent");

            foreach (string change in new[] { "route", "domain", "automatic", "disconnect", "cancel", "logout", "same-uid", "switch" })
            foreach (bool retryable in new[] { false, true })
            {
                using var network = new CancellationTokenSource();
                using var stop = new CancellationTokenSource();
                LauncherOnlineStatus.NetworkToken = network.Token;
                LauncherOnlineStatus.Current = new();
                LauncherConnectionRuntime.SiteRouteDecision = (LauncherSiteSource.ViTop, false);
                LauncherAccountClient.CurrentSession = new(5, "fixture", null);
                card = new() { Saved = () => saves++ };
                var pending = DelayWrite();
                before = LauncherAccountClient.Writes;
                LauncherAccountClient.Write = (_, _, _) => pending.Task;
                var saving = card.Request(background: false, save: true, token: stop.Token);
                await card.Request(force: true);
                switch (change)
                {
                    case "route":
                        LauncherOnlineStatus.Current = new(true, 1);
                        LauncherOnlineStatus.Current = new(false, 2);
                        break;
                    case "domain": LauncherConnectionRuntime.SiteRouteDecision = (LauncherSiteSource.ViCc, false); break;
                    case "automatic": LauncherConnectionRuntime.SiteRouteDecision = (LauncherSiteSource.ViTop, true); break;
                    case "disconnect":
                        network.Cancel();
                        LauncherOnlineStatus.NetworkToken = default;
                        break;
                    case "cancel": stop.Cancel(); break;
                    case "logout": LauncherAccountClient.CurrentSession = new(0, null, null); break;
                    case "same-uid": LauncherAccountClient.CurrentSession = new(5, "new-login", null); break;
                    case "switch": LauncherAccountClient.CurrentSession = new(6, "other-account", null); break;
                }
                if (retryable) pending.SetException(Failure(HttpStatusCode.ServiceUnavailable));
                else pending.SetResult(new("stale"));
                await saving;
                bool sameCard = change is "route" or "domain" or "automatic" or "disconnect" or "cancel";
                check(LauncherAccountClient.Writes == before + 1 && saves == 0 && reads == 0 &&
                    card.Refreshes == 0 && card.Color is null &&
                    (sameCard ? !card.Busy && card.Failure == AccountPreferences.Failure.Interrupted : card.Errors == 0),
                    $"late PUT {(retryable ? "503" : "success")} after {change} cannot retry, commit or refresh");
            }

            LauncherOnlineStatus.NetworkToken = default;
            LauncherOnlineStatus.Current = new();
            card = new() { Saved = () => saves++ };
            var first = DelayWrite();
            var second = DelayWrite();
            LauncherAccountClient.Write = (_, _, _) => first.Task;
            var previous = card.Request(background: false, save: true);
            LauncherOnlineStatus.Current = new(false, 2);
            LauncherAccountClient.Write = (_, _, _) => second.Task;
            var current = card.Request(background: false, save: true);
            before = LauncherAccountClient.Writes;
            first.SetException(Failure(HttpStatusCode.BadGateway));
            await previous.WaitAsync(TimeSpan.FromSeconds(3));
            check(card.Busy && saves == 0 && reads == 0 && LauncherAccountClient.Writes == before,
                "old mirror failure cannot replay a PUT or release the replacement save");
            second.SetResult(new("rose"));
            await current;
            check(!card.Busy && card.Color == "rose" && saves == 1 && reads == 1,
                "replacement save alone publishes and reads back");

            foreach (var status in new[] { HttpStatusCode.Forbidden, HttpStatusCode.ServiceUnavailable })
            {
                card = new() { Saved = () => saves++ };
                before = LauncherAccountClient.Writes;
                LauncherAccountClient.Write = (_, _, _) => Task.FromException<LauncherPreferenceSaveResponse>(Failure(status));
                await card.Request(background: false, save: true);
                int attempts = status == HttpStatusCode.Forbidden ? 1 : 2;
                check(LauncherAccountClient.Writes == before + attempts && card.Errors == 1 && !card.Busy &&
                    card.Failure == AccountPreferences.Failure.Save && saves == 1 && reads == 1,
                    $"PUT {(int)status} reports save failure once after {attempts} attempt(s)");
            }

            var origins = new List<string>();
            card = new() { Saved = () => saves++ };
            LauncherAccountClient.Write = (origin, color, _) =>
            {
                origins.Add(origin.Host);
                if (origins.Count != 1) return Task.FromResult(new LauncherPreferenceSaveResponse(color));
                var session = LauncherAccountClient.CurrentSession;
                LauncherAccountClient.CurrentSession = new(session.Uid, "renewed", null, session.Login);
                return Task.FromException<LauncherPreferenceSaveResponse>(Failure(HttpStatusCode.ServiceUnavailable));
            };
            await card.Request(background: false, save: true);
            check(origins is ["first.invalid", "mirror.invalid"] && saves == 2 && reads == 2 && !card.Busy,
                "same-login renewal still permits a retry on the trusted mirror");
            check(LauncherLog.Entries.All(entry => !entry.Contains(privateDetail, StringComparison.Ordinal)),
                "HTTP failure details never enter the preference log");
        }
        finally
        {
            LauncherAccountClient.CurrentSession = initialSession;
            LauncherOnlineStatus.Current = initialRoute;
            LauncherOnlineStatus.NetworkToken = initialNetwork;
            LauncherConnectionRuntime.SiteRouteDecision = initialSite;
            LauncherAccountClient.Read = read;
            LauncherAccountClient.Write = write;
        }
    }
}
