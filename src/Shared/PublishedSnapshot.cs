using System.Threading;

namespace LauncherVI;

internal sealed class PublishedSnapshot<T> where T : class
{
    private T? _current;

    internal T? Current
    {
        get => Volatile.Read(ref _current);
        set => Interlocked.Exchange(ref _current, value);
    }

    // A refresh may finish after another owner has already published a newer snapshot.
    internal bool TryPublish(T? expected, T? value) =>
        ReferenceEquals(Interlocked.CompareExchange(ref _current, value, expected), expected);
}
