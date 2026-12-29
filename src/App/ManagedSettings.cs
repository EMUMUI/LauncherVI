using LauncherVI.Engine;
using LauncherVI.Mcp;

namespace LauncherVI;

// Managed edits operate on disk snapshots. Never persist a UI draft from an unrelated page.
internal sealed record ManagedSettings(Func<LauncherSettings> Read, Func<LauncherSettings, bool> Save,
    Func<Func<bool>, bool> Replace)
{
    internal static ManagedSettings Create() => new(
        () => LauncherSettingsStore.Load(persistMigration: false),
        settings => McpToolHelpers.SaveSettingsWithBackup(settings, LauncherSettingsStore.Save),
        LauncherSettingsStore.TryReplaceSettings);
}
