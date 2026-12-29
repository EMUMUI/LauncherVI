using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LauncherVI.Engine;

/// <summary>
/// Where the "UI settings" files live, and how to read them while they are moving.
///
/// <c>appearance.json</c> and <c>connection.json</c> were pinned to
/// <c>%LOCALAPPDATA%\Ramirinko\LauncherVI</c>, which means "migrate the data directory" never
/// carried them along. The plan (docs/settings-consolidation-plan.md) moves them under
/// <see cref="LauncherPaths.DataDir"/> in three steps.
///
/// Reads can fall back to a backup or the legacy location. Writes always target the live
/// file, unless an explicit override isolates the settings from the data directory.
/// </summary>
internal static class LauncherSettingsPaths
{
    /// <summary>The consolidated location under the data directory.</summary>
    internal static string Current(string fileName) => Path.Combine(LauncherPaths.DataDir, fileName);

    internal static string? ReadDocument(string path, int maximumBytes)
    {
        using var file = File.OpenRead(path);
        if (file.Length > maximumBytes) return null;
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }

    // Each writer decides which previous document can be kept as a backup. Only
    // rotate that backup after the live replacement below has actually succeeded.
    internal static bool ReplaceDocument(string path, string text, int maximumBytes,
        bool overwrite, string? expected = null)
    {
        if (Encoding.UTF8.GetByteCount(text) > maximumBytes) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew))
                file.Write(Encoding.UTF8.GetBytes(text));
            // Also check for external editors that don't participate in a writer's lock.
            if (expected is not null && ReadDocument(path, maximumBytes) != expected) return false;
            File.Move(temporary, path, overwrite);
            return true;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException) { }
        }
    }

    // Verify the live document. Load() may fall back to a backup or defaults. Each writer
    // supplies its actual converters and reader limit so the caller cannot drift from disk.
    internal static bool MatchesSavedFile<T>(string path, T expected, JsonSerializerOptions json,
        long maximumBytes = long.MaxValue)
    {
        try
        {
            using var input = File.OpenRead(path);
            return input.Length <= maximumBytes &&
                JsonNode.DeepEquals(JsonNode.Parse(input), JsonSerializer.SerializeToNode(expected, json));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// The rolling backup next to the live file: <c>&lt;file&gt;.bak</c>.
    ///
    /// Written on every save (last good content), so a brand-new user — who never had a legacy
    /// layout and therefore gets nothing from the migration — still has a way back if the live
    /// file is ever written badly or deleted.
    /// </summary>
    internal static string Backup(string fileName) => $"{Current(fileName)}.bak";

    /// <summary>
    /// Read path for <paramref name="fileName"/>, longest chain first:
    /// live file → rolling <c>.bak</c> → legacy location.
    ///
    /// Callers must keep their own environment-variable override working (isolated test runs set
    /// it): when the override is present it wins outright and no fallback is attempted.
    /// </summary>
    internal static string ForRead(string fileName, string? environmentOverride, Func<string> legacyPath,
        Func<string, bool>? canRead = null)
    {
        if (!string.IsNullOrEmpty(environmentOverride))
            return legacyPath();

        string current = Current(fileName);
        if (File.Exists(current) && (canRead is null || CanUse(current, canRead)))
            return current;

        string backup = Backup(fileName);
        if (File.Exists(backup) && (canRead is null || CanUse(backup, canRead)))
            return backup;

        return legacyPath();
    }

    /// <summary>Prepare a save without ever treating a read fallback as the write target.</summary>
    internal static string ForWrite(string fileName, string? environmentOverride, Func<string> overridePath,
        Func<string, bool>? canRead = null)
    {
        if (!string.IsNullOrEmpty(environmentOverride))
            return overridePath();

        RollBeforeWrite(fileName, canRead);
        return Current(fileName);
    }

    /// <summary>
    /// Rolls the live file into <c>.bak</c> before it is overwritten. Best effort: a failure must
    /// never block saving the user's new choice.
    /// </summary>
    internal static void RollBeforeWrite(string fileName, Func<string, bool>? canRead = null)
    {
        try
        {
            string current = Current(fileName);
            if (!File.Exists(current) || (canRead is not null && !CanUse(current, canRead)))
                return;
            File.Copy(current, Backup(fileName), overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
                                          or NotSupportedException or ArgumentException)
        {
            LauncherLog.Write("settings", $"滚动备份失败（{fileName}）：{error.Message}");
        }
    }

    private static bool CanUse(string path, Func<string, bool> canRead)
    {
        try { return canRead(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
                                      or NotSupportedException or ArgumentException or System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
