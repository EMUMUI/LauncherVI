using System.Diagnostics;

namespace LauncherVI;

// Each exchange owns its clock. Only the last outstanding dialog resumes it.
internal sealed class CallbackBudget(TimeSpan execution, TimeSpan total)
{
    internal CallbackBudget() : this(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(3)) { }

    private readonly Stopwatch _running = Stopwatch.StartNew();
    private TaskCompletionSource? _resume;
    private int _dialogs;

    internal async Task<T> DialogAsync<T>(Func<Task<T>> show)
    {
        lock (_running)
        {
            if (++_dialogs == 1)
            {
                _running.Stop();
                _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
        try { return await show(); }
        finally
        {
            lock (_running)
            {
                if (--_dialogs == 0)
                {
                    _running.Start();
                    _resume!.SetResult();
                    _resume = null;
                }
            }
        }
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
