namespace LauncherVI;

// Owned by one UI thread. Register cleanup before starting a feature so partial starts are covered.
internal sealed class ModuleLifetime : IDisposable
{
    private readonly Action<string, Exception> _report;
    private readonly CancellationTokenSource _stop = new();
    private Task? _cancellation;

    internal ModuleLifetime(Action<string, Exception> report)
    {
        _report = report;
        Token = _stop.Token;
    }

    internal CancellationToken Token { get; }
    internal Task Cancellation => _cancellation ?? Task.CompletedTask;

    // CancelAsync marks the token immediately and runs registered callbacks off the UI thread.
    internal void RequestStop() => _cancellation ??= CancelAsync();

    private async Task CancelAsync()
    {
        try { await _stop.CancelAsync().ConfigureAwait(false); }
        catch (Exception error) { Report("lifetime.cancel", error); }
        finally { _stop.Dispose(); }
    }

    private readonly Queue<(string Name, Action Stop)> _shutdown = new();
    private readonly HashSet<string> _started = [];
    private bool _closed;

    internal bool Start(string name, Action start)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!_started.Add(name)) throw new InvalidOperationException(name);
#if MODULE_FAULT_TESTS
        if (Environment.GetEnvironmentVariable("LAUNCHER_VI_FAIL_START") == name)
            return Run(name, () => throw new InvalidOperationException("Injected startup failure"));
#endif
        return Run(name, start);
    }

    internal void OnClose(string name, Action stop)
    {
        if (_closed) { Run(name, stop); return; }
        _shutdown.Enqueue((name, stop));
    }

    internal async Task RunAsync(string name, Func<Task> work)
    {
        if (_closed) return;
        try { await ObserveAsync(name, work()).ConfigureAwait(true); }
        catch (OperationCanceledException) { }
        catch (Exception error) { Report(name, error); }
    }

    // Already-started work can own a process even when shutdown has begun.
    internal async Task ObserveAsync(string name, Task work)
    {
        try { await work.ConfigureAwait(true); }
        catch (OperationCanceledException) { }
        catch (Exception error) { Report(name, error); }
    }

    internal bool TryRun(string name, Action action)
    {
        if (_closed) return false;
#if MODULE_FAULT_TESTS
        if (name.StartsWith("account.", StringComparison.Ordinal) &&
            Environment.GetEnvironmentVariable("LAUNCHER_VI_FAIL_START") == name && _started.Add(name))
            return Run(name, () => throw new InvalidOperationException("Injected account failure"));
#endif
        return Run(name, action);
    }

    private bool Run(string name, Action action)
    {
        try { action(); return true; }
        catch (Exception error) { Report(name, error); return false; }
    }

    private void Report(string name, Exception error)
    {
        try { _report(name, error); }
        catch (Exception) { /* Reporting must not interrupt teardown. */ }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        while (_shutdown.TryDequeue(out var step))
            Run(step.Name, step.Stop);
        RequestStop();
    }
}
