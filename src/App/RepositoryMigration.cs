namespace LauncherVI.Engine;

internal static class RepositoryMigration
{
    internal static ModMigrationSummary MigrateDefaultMods(InstalledBuild build, string? lastUsed,
        IReadOnlySet<string>? excluded, IReadOnlySet<string>? chosen) =>
        LauncherWorkshopStore.MigrateDefaultMods(build, lastUsed, excluded, chosen);
}
