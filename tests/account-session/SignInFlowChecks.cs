using Snapshot = LauncherVI.LauncherSessionState.Snapshot;

namespace LauncherVI;

internal sealed class LauncherCcSignInUnavailableException : Exception;

internal static class SignInFlowChecks
{
    internal static async Task RunAsync()
    {
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            Console.WriteLine("PASS sign-in " + name);
        }

        foreach (var mode in new[] { "late", "cancel", "network", "replaced", "denied", "close" })
        {
            using var network = new CancellationTokenSource();
            using var lifetime = new CancellationTokenSource();
            var exchange = new TaskCompletionSource<(LauncherAccount, Snapshot)>();
            var browser = new TaskCompletionSource<bool>();
            var applied = new TaskCompletionSource();
            var login = new Snapshot(1, "test", null);
            var account = new LauncherAccount("test", "", "", []) { Uid = 1 };
            int starts = 0, pages = 0, revokes = 0, opens = 0, commits = 0;
            Action? pending = null;
            SignInFailure? error = null;
            var flow = new SignInFlow(() => login, () => network.Token, () => false,
                (_, _, publish) => { starts++; publish(new Uri("https://test.invalid")); return exchange.Task; },
                _ => { opens++; return browser.Task; },
                expected => { if (login.SameLogin(expected)) revokes++; return Task.CompletedTask; });
            Task Run() => flow.RunAsync(new("en", "", "", ""), lifetime.Token,
                work => { pending = work; return true; }, () => { }, () => pages++,
                (_, _, _) => { commits++; return applied.Task; }, failure => error = failure, work => _ = work());
            var first = Run();
            await Run();
            pending!();
            var open = flow.OpenAsync();
            Check(starts == 1 && pages == 1 && await flow.OpenAsync() == null && opens == 1, mode + " single attempt");
            if (mode is "cancel" or "replaced") await flow.CancelAsync();
            if (mode == "network") network.Cancel();
            if (mode == "close") lifetime.Cancel();
            if (mode == "denied") exchange.SetException(new LauncherAuthorizationDeniedException());
            else
            {
                var signed = login;
                if (mode == "replaced") login = new Snapshot(1, "new", null);
                exchange.SetResult((account, signed));
            }
            browser.SetResult(false);
            Check(await open == null, mode + " stale browser");
            applied.SetResult();
            await first;
            pending!();
            Check(!flow.Busy && pages == 1 && commits == (mode == "late" ? 1 : 0) &&
                revokes == (mode == "cancel" ? 1 : 0) && (error != null) == (mode == "denied"), mode + " cleanup");
            if (mode == "denied")
            {
                await Run();
                Check(starts == 2 && !flow.Busy, "retry after refusal");
            }
        }
    }
}
