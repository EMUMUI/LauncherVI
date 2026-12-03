using System.IO;
using System.Text.Json;

namespace LauncherVI.Engine;

/// <summary>One build of a repository version that was downloaded and verified.</summary>
internal sealed class InstalledBuild
{
    public string Repo { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string BuildId { get; set; } = string.Empty;
    public string Directory { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public string InstalledAt { get; set; } = string.Empty;
}

/// <summary>
/// Local record of downloaded repository builds, keyed by repo + version + build.
/// Kept apart from the adapter deploy store: these come from the site catalog and
/// each build has its own EXE, hash and directory, so a version switch never mixes
/// two builds.
/// </summary>
internal static class LauncherInstalledBuilds
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static string StoreFile => Path.Combine(LauncherPaths.DataDir, "launcher-builds.json");

    internal static IReadOnlyList<InstalledBuild> Load()
    {
        lock (Gate)
        {
            try
            {
                if (!System.IO.File.Exists(StoreFile))
                    return [];
                string json = System.IO.File.ReadAllText(StoreFile);
                var list = JsonSerializer.Deserialize<List<InstalledBuild>>(json, Options) ?? [];
                return list.Where(entry => entry.Repo.Length > 0 && entry.Version.Length > 0 &&
                                           entry.BuildId.Length > 0 && entry.FileName.Length > 0).ToArray();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                LauncherLog.Write("repository", $"读取已部署构建记录失败：{error.Message}");
                return [];
            }
        }
    }

    /// <summary>The recorded build, but only while its EXE is still there at the recorded size.</summary>
    internal static InstalledBuild? Find(string repo, string version, string buildId)
    {
        InstalledBuild? entry = Load().FirstOrDefault(item =>
            string.Equals(item.Repo, repo, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.Version, version, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.BuildId, buildId, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
            return null;
        try
        {
            string file = Path.Combine(entry.Directory, entry.FileName);
            return System.IO.File.Exists(file) && new FileInfo(file).Length == entry.SizeBytes ? entry : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    internal static bool IsVersionInstalled(string repo, string version) =>
        Load().Any(item => string.Equals(item.Repo, repo, StringComparison.OrdinalIgnoreCase) &&
                           string.Equals(item.Version, version, StringComparison.OrdinalIgnoreCase) &&
                           Find(repo, version, item.BuildId) is not null);

    internal static InstalledBuild Record(InstalledBuild entry)
    {
        lock (Gate)
        {
            var list = Load().ToList();
            list.RemoveAll(item => Same(item, entry));
            list.Add(entry);
            Write(list);
            return entry;
        }
    }

    internal static bool Forget(string repo, string version, string buildId)
    {
        lock (Gate)
        {
            var list = Load().ToList();
            int removed = list.RemoveAll(item =>
                string.Equals(item.Repo, repo, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.Version, version, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.BuildId, buildId, StringComparison.OrdinalIgnoreCase));
            if (removed == 0)
                return false;
            Write(list);
            return true;
        }
    }

    private static bool Same(InstalledBuild left, InstalledBuild right) =>
        string.Equals(left.Repo, right.Repo, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Version, right.Version, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.BuildId, right.BuildId, StringComparison.OrdinalIgnoreCase);

    private static void Write(List<InstalledBuild> list)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StoreFile) ?? LauncherPaths.DataDir);
            System.IO.File.WriteAllText(StoreFile, JsonSerializer.Serialize(list, Options));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LauncherLog.Write("repository", $"写入已部署构建记录失败：{error.Message}");
        }
    }
}
