namespace LauncherVI;

internal sealed class SignInAttempt : IDisposable
{
    private readonly CancellationTokenSource _attempt;
    private readonly CancellationTokenSource _timeout;
    private readonly CancellationTokenSource _linked;
    internal CancellationToken Token { get; }
    internal bool IsCancellationRequested => Token.IsCancellationRequested;
    internal bool TimedOut => _timeout.IsCancellationRequested && !_attempt.IsCancellationRequested;

    internal SignInAttempt(CancellationToken lifetime, CancellationToken network, TimeSpan? timeout = null)
    {
        _attempt = CancellationTokenSource.CreateLinkedTokenSource(lifetime, network);
        _timeout = new(timeout ?? TimeSpan.FromMinutes(5));
        _linked = CancellationTokenSource.CreateLinkedTokenSource(_attempt.Token, _timeout.Token);
        Token = _linked.Token;
    }

    internal async Task CancelAsync()
    {
        try { await _attempt.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* Cancellation callbacks must not prevent cleanup. */ }
    }

    public void Dispose()
    {
        _linked.Dispose();
        _timeout.Dispose();
        _attempt.Dispose();
    }
}
