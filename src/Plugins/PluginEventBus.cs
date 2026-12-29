using LauncherVI.Engine;
using LauncherVI.Plugins;

namespace LauncherVI;

// The window owns the root. Each facade receives a disposable subscription scope.
internal sealed class PluginEventBus : ILauncherEvents, IDisposable
{
    private readonly PluginEventBus? _parent;
    private bool _closed;
    public event EventHandler<LanguageChangedEventArgs>? LanguageChanged;
    public event EventHandler<RepositoryChangedEventArgs>? RepositoryChanged;

    internal PluginEventBus(PluginEventBus? parent = null)
    {
        _parent = parent;
        if (parent is null) return;
        parent.LanguageChanged += OnLanguage;
        parent.RepositoryChanged += OnRepository;
    }

    internal void RaiseLanguageChanged(string language) => OnLanguage(this, new(language));
    internal void RaiseRepositoryChanged(string id, string name) => OnRepository(this, new(id, name));

    private void OnLanguage(object? sender, LanguageChangedEventArgs args) => Publish(LanguageChanged, args);
    private void OnRepository(object? sender, RepositoryChangedEventArgs args) => Publish(RepositoryChanged, args);

    private void Publish<T>(EventHandler<T>? subscribers, T args) where T : EventArgs =>
        PluginCallbacks.Publish(subscribers, handler =>
        {
            if (!_closed) handler(this, args);
        }, error => LauncherLog.Write("plugins", $"{typeof(T).Name} 处理失败：{error.Message}"));

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        if (_parent is not null)
        {
            _parent.LanguageChanged -= OnLanguage;
            _parent.RepositoryChanged -= OnRepository;
        }
        LanguageChanged = null;
        RepositoryChanged = null;
    }
}
