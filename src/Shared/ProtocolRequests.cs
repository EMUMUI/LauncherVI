namespace LauncherVI;

// Each window serializes navigation and accepts the latest request after a dialog closes.
internal sealed class ProtocolRequests
{
    private readonly SemaphoreSlim _gate = new(1);
    private CancellationTokenSource? _current;
    private LauncherProtocolRequest? _last;
    private long _tick;
    internal int Generation { get; private set; }

    internal CancellationToken TokenFor(int generation) =>
        generation == Generation && _current != null ? _current.Token : new CancellationToken(true);

    internal static string PageResult(string? target, string? page) =>
        page != null && (page == (target ?? "home") || page == "settings/" + target ||
            (target == "settings" && page == "settings/general")) ? "page_opened" : "unverified";

    internal static string PickerResult(string? target, bool open, string? displayed) =>
        open && !string.IsNullOrWhiteSpace(target) && string.Equals(displayed, target, StringComparison.OrdinalIgnoreCase)
            ? "picker_opened" : "unverified";

    internal bool Accept(LauncherProtocolRequest request, long now)
    {
        if (request.Activation != LauncherProtocolActivation.ReloadSettings &&
            _last is { } last && now - _tick < 1200 && last.Activation == request.Activation &&
            Same(last.Target, request.Target) && Same(last.Version, request.Version) &&
            Same(last.Build, request.Build) && Same(last.Repo, request.Repo) && Same(last.Source, request.Source))
            return false;
        _last = request;
        _tick = now;
        return true;

        static bool Same(string? a, string? b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
    }

    internal async Task RunAsync(CancellationToken lifetime, Action<int> begin, Func<int, Task> run)
    {
        if (lifetime.IsCancellationRequested) return;
        int generation = ++Generation;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var previous = _current;
        _current = request;
        try
        {
            if (previous is not null) _ = CancelAsync(previous);
            begin(generation);
            await _gate.WaitAsync(request.Token);
            try
            {
                if (generation == Generation && !request.IsCancellationRequested) await run(generation);
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally { if (_current == request) _current = null; }
    }

    private static async Task CancelAsync(CancellationTokenSource previous)
    {
        try { await previous.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* Superseded navigation must release the queue. */ }
    }
}
