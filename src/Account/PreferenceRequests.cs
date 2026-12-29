namespace LauncherVI;

internal sealed class PreferenceRequests(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private object? _current;
    private bool _queued;
    private long? _fetched;

    internal object? Begin(bool background, bool force, bool open)
    {
        if (background && _current is not null)
        {
            _queued |= force;
            return null;
        }
        if (background && !force && _fetched is long fetched &&
            _time.GetElapsedTime(fetched) < TimeSpan.FromSeconds(open ? 10 : 120))
            return null;
        _queued = false;
        return _current = new object();
    }

    internal bool Current(object request) => ReferenceEquals(_current, request);
    internal void Invalidate() => _fetched = null;
    internal void MarkFetched() => _fetched = _time.GetTimestamp();

    internal bool End(object request)
    {
        if (!Current(request)) return false;
        _current = null;
        return _queued;
    }
}
