using System.Diagnostics;
using Microsoft.UI.Xaml.Media;

namespace LauncherVI;

/// <summary>
/// Drives theme playback from the XAML composition render loop and exposes a
/// monotonic elapsed time together with a bounded frame delta.
/// </summary>
internal sealed class LauncherThemeRenderClock : IDisposable
{
    internal static readonly TimeSpan DefaultMaxDelta = TimeSpan.FromMilliseconds(250);

    private readonly Stopwatch _stopwatch = new();
    private readonly TimeSpan _maxDelta;
    private TimeSpan _lastElapsed;
    private bool _hasRendered;
    private bool _isRunning;
    private bool _isDisposed;

    internal LauncherThemeRenderClock(TimeSpan? maxDelta = null)
    {
        _maxDelta = maxDelta ?? DefaultMaxDelta;
        if (_maxDelta <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maxDelta), "The render delta limit must be greater than zero.");
    }

    internal event EventHandler<LauncherThemeRenderTickEventArgs>? Tick;

    internal bool IsRunning => _isRunning;

    internal TimeSpan MaxDelta => _maxDelta;

    internal TimeSpan Elapsed => _stopwatch.Elapsed;

    internal void Start()
    {
        ThrowIfDisposed();
        if (_isRunning)
            return;

        _stopwatch.Restart();
        _lastElapsed = TimeSpan.Zero;
        _hasRendered = false;
        _isRunning = true;

        // Remove first so a previously interrupted lifecycle cannot leave a
        // duplicate subscription behind.
        CompositionTarget.Rendering -= OnRendering;
        CompositionTarget.Rendering += OnRendering;
    }

    internal void Stop()
    {
        if (_isDisposed)
            return;

        _isRunning = false;
        _stopwatch.Stop();
        _hasRendered = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        Stop();
        _isDisposed = true;
        GC.SuppressFinalize(this);
    }

    private void OnRendering(object? sender, object args)
    {
        if (!_isRunning)
            return;

        TimeSpan elapsed = _stopwatch.Elapsed;
        TimeSpan delta = _hasRendered ? elapsed - _lastElapsed : TimeSpan.Zero;
        if (delta < TimeSpan.Zero)
            delta = TimeSpan.Zero;
        else if (delta > _maxDelta)
            delta = _maxDelta;

        // Keep the raw render timestamp as the next baseline. This caps one
        // stalled interval without replaying the stalled time on later frames.
        _lastElapsed = elapsed;
        _hasRendered = true;
        Tick?.Invoke(this, new LauncherThemeRenderTickEventArgs(elapsed, delta));
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
            throw new ObjectDisposedException(nameof(LauncherThemeRenderClock));
    }
}

internal sealed class LauncherThemeRenderTickEventArgs : EventArgs
{
    internal LauncherThemeRenderTickEventArgs(TimeSpan elapsed, TimeSpan delta)
    {
        Elapsed = elapsed;
        Delta = delta;
    }

    /// <summary>Total Stopwatch time elapsed since the current Start call.</summary>
    internal TimeSpan Elapsed { get; }

    /// <summary>Time since the previous render callback, capped by MaxDelta.</summary>
    internal TimeSpan Delta { get; }
}
