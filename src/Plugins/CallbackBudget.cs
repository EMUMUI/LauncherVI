using System.Diagnostics;

namespace LauncherVI;

// Each exchange owns its clock. Only the last host wait resumes the execution clock.
internal sealed class CallbackBudget(TimeSpan execution, TimeSpan total)
{
    internal static readonly TimeSpan HostLimit = TimeSpan.FromMinutes(3);
    internal CallbackBudget() : this(TimeSpan.FromSeconds(5), HostLimit) { }

    private readonly Stopwatch _running = Stopwatch.StartNew();
    private TaskCompletionSource? _resume;
    private int _hostWaits;

    private void Pause()
    {
        lock (_running)
        {
            if (++_hostWaits != 1) return;
            _running.Stop();
            _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private void Resume()
    {
        lock (_running)
        {
            if (--_hostWaits != 0) return;
            _running.Start();
            _resume!.SetResult();
            _resume = null;
        }
    }

    internal void Post(SynchronizationContext ui, SendOrPostCallback dispatch)
    {
        Pause();
        try { ui.Post(state => { Resume(); dispatch(state); }, null); }
        catch { Resume(); throw; }
    }

    internal async Task<T> DialogAsync<T>(Func<Task<T>> show)
    {
        Pause();
        try { return await show(); }
        finally { Resume(); }
    }

    internal async Task<T> WaitAsync<T>(Task<T> pending, CancellationToken token)
    {
        long start = Stopwatch.GetTimestamp();
        while (true)
        {
            TimeSpan remaining;
            Task? resume;
            lock (_running)
            {
                remaining = execution - _running.Elapsed;
                resume = _resume?.Task;
            }
            var limit = total - Stopwatch.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero || limit <= TimeSpan.Zero) throw new TimeoutException();
            if (resume != null)
            {
                if (await Task.WhenAny(resume, pending).WaitAsync(limit, token).ConfigureAwait(false) == pending)
                    return await pending.ConfigureAwait(false);
                continue;
            }

            if (remaining > limit) remaining = limit;
            if (remaining < TimeSpan.FromMilliseconds(1)) remaining = TimeSpan.FromMilliseconds(1);
            try { return await pending.WaitAsync(remaining, token).ConfigureAwait(false); }
            catch (TimeoutException) when (!pending.IsCompleted) { }
        }
    }
}
