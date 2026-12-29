using LauncherVI.Engine;

namespace LauncherVI;

internal static class WorkshopRunInventory
{
    internal static KnownGoodRun.Mod[]? Read(ModTargetBuild build)
    {
        try
        {
            List<WorkshopInstalledRecord> records;
            lock (LauncherWorkshopRegistry.MutationGate)
                records = LauncherWorkshopRegistry.Default().ReadInventory();
            var mods = records.Where(m => LauncherWorkshopStore.MatchesTargetBuild(m, build))
                .Select(m => new KnownGoodRun.Mod(m.Id, m.DisplayName, m.Version, m.Enabled)).Take(513).ToArray();
            return mods.Length > 512 ? null : mods;
        }
        catch (Exception e)
        {
            LauncherLog.Write("launch", $"Recovery Mod list unavailable ({e.GetType().Name})");
            return null;
        }
    }
}
