using LauncherVI.Plugins;

namespace LauncherVI;

/// <summary>Bounded per-window cache shared by companion widgets. Never used for write decisions.</summary>
internal sealed class PluginModStatusCache
{
    private readonly object _gate = new();
    private sealed class Entry(long stamp)
    {
        internal readonly long Stamp = stamp;
        internal ModBridgeSnapshot? Value;
    }

    private readonly Dictionary<string, Entry> _values = new(StringComparer.OrdinalIgnoreCase);

    internal ModBridgeSnapshot Read(string modId, Func<string, ModBridgeSnapshot> load, long now)
    {
        Entry pending;
        lock (_gate)
        {
            if (_values.TryGetValue(modId, out var item) && item.Value is { } cached &&
                now - item.Stamp is >= 0 and < 1500)
                return cached;
            if (_values.Count >= 128 && item is null) _values.Clear();
            _values[modId] = pending = new Entry(now);
        }

        // A newer read or Clear detaches this entry, so a late result cannot replace it.
        var value = load(modId);
        lock (_gate) pending.Value = value;
        return value;
    }

    internal void Clear()
    {
        lock (_gate) _values.Clear();
    }
}
