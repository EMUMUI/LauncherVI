namespace LauncherVI;

internal sealed class PreferenceRequests
{
    private object? _current;
    private bool _queued;
    private DateTimeOffset _fetched;

    internal object? Begin(bool background, bool force, bool open)
    {
        if (background && _current is not null)
        {
            _queued |= force;
            return null;
        }
        if (background && !force && DateTimeOffset.UtcNow - _fetched < TimeSpan.FromSeconds(open ? 10 : 120))
            return null;
        _queued = false;
        return _current = new object();
    }

    internal bool Current(object request) => ReferenceEquals(_current, request);
    internal void MarkFetched() => _fetched = DateTimeOffset.UtcNow;

    internal bool End(object request)
    {
        if (!Current(request)) return false;
        _current = null;
        return _queued;
    }
}
