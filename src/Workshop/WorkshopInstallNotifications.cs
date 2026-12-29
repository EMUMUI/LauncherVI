namespace LauncherVI;

// These notifications only invalidate a view. Installation, removal and confirmation
// requests still return their own result directly to the caller.
internal sealed class WorkshopInstallNotifications
{
    private readonly ModuleEvent<EventArgs> _plugins = new();
    private readonly ModuleEvent<EventArgs> _mods = new();
    private readonly ModuleEvent<EventArgs> _themes = new();

    internal IModuleNotifications<EventArgs> Plugins => _plugins;
    internal IModuleNotifications<EventArgs> Mods => _mods;
    internal IModuleNotifications<EventArgs> Themes => _themes;

    internal void PluginsChanged() => _plugins.Publish(EventArgs.Empty);
    internal void ModsChanged() => _mods.Publish(EventArgs.Empty);
    internal void ThemesChanged() => _themes.Publish(EventArgs.Empty);
}
