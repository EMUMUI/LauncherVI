namespace LauncherVI;

// Only settings consumers depend on a successful document read.
internal static class SettingsReload
{
    internal static bool Run(ModuleManager modules, Action load, Action routes, Action theme,
        Func<bool> language, Action caption, Action labels, Action configuration,
        Action plugins, Action widgets, Action appearance, Action repositories,
        Action schedule, Action concurrency, Action updates)
    {
        bool loaded = modules.Core.TryRun("reload.settings", load);
        bool ok = modules.Connection.TryRun("reload.routes", routes);
        bool themed = modules.Theme.TryRun("reload.theme", theme);
        if (!loaded)
        {
            if (themed) modules.Theme.TryRun("reload.appearance", appearance);
            return false;
        }

        bool changed = false;
        ok &= modules.Core.TryRun("reload.language", () => changed = language());
        if (changed)
        {
            ok &= modules.Theme.TryRun("reload.caption", caption);
            ok &= modules.Core.TryRun("reload.labels", labels);
            ok &= modules.Core.TryRun("reload.configuration", configuration);
            ok &= modules.Plugin.TryRun("reload.plugins", plugins);
            ok &= modules.Widgets.TryRun("reload.widgets", widgets);
        }
        if (themed) ok &= modules.Theme.TryRun("reload.appearance", appearance);
        ok &= modules.Repository.TryRun("reload.repositories", repositories);
        ok &= modules.Repository.TryRun("reload.schedule", schedule);
        ok &= modules.Update.TryRun("reload.concurrency", concurrency);
        ok &= modules.Update.TryRun("reload.updates", updates);
        return themed && ok && !modules.Stopping;
    }
}
