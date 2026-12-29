using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace LauncherVI.Plugins;

/// <summary>
/// Optional helper for an IGameProcessObserver. Own one per plugin and dispose it in Shutdown.
/// One private child per event reads one UTF-8 JSON line from stdin and exits with code zero.
/// Does not provide a security sandbox. Only run a trusted worker shipped with your plugin.
/// </summary>
public sealed class ProcessObserverWorker : IGameProcessObserver, IDisposable
{
    private readonly Channel<GameProcessEvent> _events = Channel.CreateBounded<GameProcessEvent>(32);
    private readonly CancellationTokenSource _stop = new();
    private readonly TimeSpan _timeout;
    private readonly string _executable;

    public Task Completion { get; }

    public ProcessObserverWorker(string executable, TimeSpan timeout)
    {
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new ArgumentException("Expected a full worker path.", nameof(executable));
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(timeout));
        _timeout = timeout;
        _executable = executable;
        Completion = Task.Run(ConsumeAsync);
    }

    public void OnGameProcessChanged(GameProcessEvent change)
    {
        if (!_events.Writer.TryWrite(change))
            throw new InvalidOperationException("Observer stopped or its event queue is full.");
    }

    public void Dispose()
    {
        if (!_events.Writer.TryComplete()) return;
        // The cancellation callback kills a process tree. Never run it on the caller's UI thread.
        _ = RequestStopAsync();
    }

    private async Task RequestStopAsync()
    {
        try { await _stop.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* ConsumeAsync also owns final process cleanup. */ }
    }

    private async Task ConsumeAsync()
    {
        try
        {
            await foreach (var change in _events.Reader.ReadAllAsync(_stop.Token))
            {
                _stop.Token.ThrowIfCancellationRequested();
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                deadline.CancelAfter(_timeout);
                using var worker = Process.Start(new ProcessStartInfo(_executable)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    StandardInputEncoding = new UTF8Encoding(false),
                    ArgumentList = { "--observe-game-event" }
                }) ?? throw new InvalidOperationException("Worker did not start.");
                // A blocked pipe write may not honor cancellation until the reader exits.
                using var stopWorker = deadline.Token.Register(() =>
                {
                    try { worker.Kill(entireProcessTree: true); }
                    catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                    { /* Already exited or unavailable. The finally block checks again. */ }
                });
                try
                {
                    var line = JsonSerializer.Serialize(change);
                    await worker.StandardInput.WriteLineAsync(line.AsMemory(), deadline.Token).ConfigureAwait(false);
                    await worker.StandardInput.FlushAsync(deadline.Token).ConfigureAwait(false);
                    worker.StandardInput.Close();
                    await worker.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                    deadline.Token.ThrowIfCancellationRequested();
                    if (worker.ExitCode != 0)
                        throw new InvalidOperationException($"Observer exited with {worker.ExitCode}.");
                }
                finally
                {
                    if (!worker.HasExited)
                    {
                        try { worker.Kill(entireProcessTree: true); }
                        catch (InvalidOperationException) when (worker.HasExited) { }
                        // Kill requests termination asynchronously. Completion is the drain barrier.
                        await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            Trace.TraceWarning("Observer stopped: {0}", error.GetType().Name);
            throw;
        }
        finally
        {
            _events.Writer.TryComplete();
        }
    }
}
