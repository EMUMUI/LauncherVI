using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using LauncherVI.Engine;

namespace LauncherVI;

internal static partial class LauncherAppearanceFile
{
    internal const int MaximumBytes = 16 * 1024;

    internal static JsonNode? ToDocument(LauncherAppearanceSettings settings) =>
        JsonSerializer.SerializeToNode(settings, Json);

    private static bool Isolated => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LAUNCHER_APPEARANCE_DIR"));
    private static string LivePath(bool isolated) => isolated ? FilePath() : LauncherSettingsPaths.Current("appearance.json");

    internal static bool SaveVerified(LauncherAppearanceSettings settings) =>
        Save(settings) && LauncherSettingsPaths.MatchesSavedFile(LivePath(Isolated), settings, Json, MaximumBytes);

    // A full-document caller (MCP) can only replace the version it read. The shell supplies
    // a narrow edit instead, evaluated against the latest document under the same lock.
    internal static bool Save(LauncherAppearanceSettings settings) =>
        TryWrite(current => settings.DiskRevision is null || current.DiskRevision == settings.DiskRevision
            ? settings : null, out _);

    internal static bool TryWrite(Func<LauncherAppearanceSettings, LauncherAppearanceSettings?> edit,
        out LauncherAppearanceSettings? current)
    {
        current = null;
        try
        {
            bool isolated = Isolated;
            string path = LivePath(isolated);
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
            using var gate = new Mutex(false, @"Global\LauncherVI.Appearance." + key);
            try { if (!gate.WaitOne(0)) return false; }
            catch (AbandonedMutexException) { /* Acquired. Always re-read the file below. */ }
            try
            {
                bool exists = File.Exists(path);
                string? observed = exists ? ReadDocument(path) : null;
                if (exists && observed is null) return false;
                var source = Load(observed);
                bool valid = exists && !string.IsNullOrEmpty(source.DiskRevision);
                if (exists && !valid)
                {
                    // Repair only from a readable fallback. Never rotate a damaged file.
                    source = Load();
                    if (string.IsNullOrEmpty(source.DiskRevision)) return false;
                }
                current = source;
                var selected = edit(source);
                if (selected is null) return false;
                if (valid && ReferenceEquals(selected, source)) return true;

                var next = Normalize(selected);
                string text = JsonSerializer.Serialize(next, Json);
                if (!LauncherSettingsPaths.ReplaceDocument(path, text, MaximumBytes, exists, observed))
                {
                    current = null;
                    return false;
                }
                current = next with { DiskRevision = text };
                if (valid && !isolated)
                    RollBackup(LauncherSettingsPaths.Backup("appearance.json"), source.DiskRevision!, next.WallpaperSource);
                return true;
            }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception error) when (IsPathError(error) || error is WaitHandleCannotBeOpenedException or JsonException)
        {
            return false;
        }
    }

    private static LauncherAppearanceSettings Normalize(LauncherAppearanceSettings settings)
    {
        string? accent = LauncherPalette.NormalizeLauncherAccentId(settings.LauncherAccentId);
        return settings with
        {
            UiScale = settings.ScaleMode == AppearanceScaleMode.Custom ? settings.UiScale : null,
            LauncherAccentId = accent,
            SoundMode = LauncherAppearanceSettings.NormalizeSoundMode(settings.SoundMode),
            IntroMotion = LauncherAppearanceSettings.NormalizeMotionPreset(settings.IntroMotion),
            LoadingMotion = LauncherAppearanceSettings.NormalizeMotionPreset(settings.LoadingMotion),
            PageMotion = LauncherAppearanceSettings.NormalizeMotionPreset(settings.PageMotion),
            DialogMotion = LauncherAppearanceSettings.NormalizeMotionPreset(settings.DialogMotion),
            ControlMotion = LauncherAppearanceSettings.NormalizeMotionPreset(settings.ControlMotion),
            AccentMode = settings.AccentMode == "custom" && accent is not null ? "custom" : "wallpaper"
        };
    }

    // Rotation is best effort and starts only after a successful replacement. A locked
    // backup keeps its media. Never let a cleanup failure turn a committed save into a retry.
    private static void RollBackup(string backup, string previous, string? liveSource)
    {
        try
        {
            TryReadCustomSource(backup, out var retire);
            if (!LauncherSettingsPaths.ReplaceDocument(backup, previous, MaximumBytes, overwrite: true)) return;
            if (retire is not null && !SameWallpaper(retire, liveSource) &&
                TryReadCustomSource(backup, out var retained) && !SameWallpaper(retire, retained))
                LauncherWallpaperStore.RemoveImportedCopy(retire);
        }
        catch (Exception error) when (IsPathError(error)) { }
    }
}
