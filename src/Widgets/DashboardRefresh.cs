using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace LauncherVI;

// Owned by the widget dispatcher. A superseded request cannot publish even if the client ignores cancellation.
internal sealed class DashboardRefresh
{
    private readonly ModuleLifetime _owner;
    private CancellationTokenSource? _current;

    internal DashboardRefresh(ModuleLifetime owner)
    {
        _owner = owner;
        owner.OnClose("dashboard.stop", Cancel);
    }

    internal void Cancel()
    {
        if (_current is not { } previous) return;
        _current = null;
        _ = _owner.CompleteAsync("dashboard.cancel", async () =>
        {
            try { await previous.CancelAsync().ConfigureAwait(false); }
            finally { previous.Dispose(); }
        });
    }

    internal Task RunAsync<T>(Func<CancellationToken, Task<T>> fetch, Action<T?> publish) where T : class =>
        _owner.RunAsync("dashboard.refresh", async () =>
        {
            Cancel();
            var current = _current = CancellationTokenSource.CreateLinkedTokenSource(_owner.Token);
            var token = current.Token;
            try
            {
                T? result;
                try { result = await fetch(token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception error) when (error is OperationCanceledException or HttpRequestException or IOException
                    or InvalidDataException or JsonException or InvalidOperationException or NotSupportedException or UriFormatException)
                {
                    result = null;
                }
                if (_current == current && !_owner.Token.IsCancellationRequested) publish(result);
            }
            finally
            {
                if (_current == current)
                {
                    _current = null;
                    current.Dispose();
                }
            }
        });
}
