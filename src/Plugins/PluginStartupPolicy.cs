using LauncherVI.Plugins;

namespace LauncherVI;

internal static class PluginStartupPolicy
{
    internal const string DanmakuId = "com.launcher.danmaku";

    internal static bool IsBundledDanmaku(PluginManifest manifest, string folderName, bool isBuiltIn) =>
        isBuiltIn &&
        string.Equals(manifest.Id, DanmakuId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(folderName, manifest.Id, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(manifest.EntryAssembly, "LauncherV.Danmaku.dll", StringComparison.OrdinalIgnoreCase);

    private const string ConsentFile = "plugins-dll-consent.v1";

    internal static bool HasConsent(string directory)
    {
        try
        {
            using var input = File.OpenRead(Path.Combine(directory, ConsentFile));
            return input.ReadByte() == 1 && input.ReadByte() == -1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static bool TrySetConsent(string directory, bool allowed)
    {
        try
        {
            string path = Path.Combine(directory, ConsentFile);
            if (allowed)
            {
                Directory.CreateDirectory(directory);
                string temporary = path + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllBytes(temporary, [1]);
                    File.Move(temporary, path, overwrite: true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            else File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static bool Strict(bool forced, bool optedIn, bool readFailed) =>
        forced || !optedIn || readFailed;

    internal static bool AllowsEntry(PluginManifest manifest, bool declarativeOnly) =>
        !declarativeOnly || manifest.EntryAssembly.Length == 0;

    internal static bool ShouldDisable(PluginManifest manifest, string folderName, bool isBuiltIn,
        bool initiallyDisabled, bool listed, bool? explicitChoice, bool settingsReadFailed)
    {
        // 旧版首次扫描会把所有插件加入禁用列表。只有玩家操作开关才会另存布尔偏好。
        // 仅内置弹幕可忽略旧的自动禁用记录。无法读取偏好时不推断玩家意愿。
        if (IsBundledDanmaku(manifest, folderName, isBuiltIn) && manifest.DefaultEnabled)
            return explicitChoice == false || (explicitChoice is null && settingsReadFailed);

        return initiallyDisabled || listed || (!manifest.DefaultEnabled && explicitChoice != true);
    }
}
