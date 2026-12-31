using System.IO;
using System.Security;
using LauncherVI.Engine;
using LauncherVI.Updates;

namespace LauncherVI;

internal sealed class UpdateStaging(Func<LauncherSettings> readSettings)
{
    internal void Clear(VerifiedUpdatePackage package)
    {
        if (ExistingDirectory() is { } staging) StagedUpdateStore.ClearVerified(staging, package);
    }

    private string? ExistingDirectory() =>
        HasCustomUpdateRoot() ? UpdateStagingDirectorySafe() : DefaultUpdateStagingDirectory();

    internal async Task<VerifiedUpdatePackage?> LoadAsync(CancellationToken token)
    {
        if (token.IsCancellationRequested || !UpdateTrustConfiguration.Compiled.IsConfigured)
            return null;

        string? staging = ExistingDirectory();
        if (staging is null || !File.Exists(StagedUpdateStore.GetMetadataPath(staging)))
            return null;

        string? installDir = UpdateWatchdog.TryGetCurrentInstallDirectory();
        string? installedRuntime = null;
        try
        {
            if (installDir is not null)
                installedRuntime = await Task.Run(() => UpdateRuntimeIdentity.Capture(installDir), token).ConfigureAwait(true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return null;
        }

        var loaded = await Task.Run(() =>
        {
            bool ok = StagedUpdateStore.TryLoadValid(staging, LauncherBuildInfo.Version,
                out UpdateRelease? rel, out string? pkg, out string? why, installedRuntime);
            return (Ok: ok, Release: rel, Package: pkg, Reason: why);
        }, token).ConfigureAwait(true);

        if (token.IsCancellationRequested)
            return null;

        if (!loaded.Ok || loaded.Release is null || loaded.Package is null)
        {
            if (loaded.Reason is not null)
                LauncherLog.Write("update", $"已清理失效的暂存更新包：{loaded.Reason}");
            return null;
        }

        UpdateRelease release = loaded.Release;
        string package = loaded.Package;
        bool skipped = string.Equals(readSettings().Updates.SkippedTag, release.Version, StringComparison.OrdinalIgnoreCase);
        bool blockedByRollback = false;
        if (installDir is not null)
        {
            RollbackStateRecord? rollbackState = UpdateWatchdog.TryReadRollbackState(installDir);
            blockedByRollback = UpdateWatchdog.ShouldSuppressAutoUpdate(rollbackState, release.Version, out bool clearRollback);
            if (clearRollback)
                UpdateWatchdog.TryClearRollbackState(installDir);
        }

        if (skipped || blockedByRollback)
        {
            LauncherLog.Write("update", $"暂存更新包 {release.Version} 命中跳过/回退保护，已忽略并清理");
            StagedUpdateStore.ClearVerified(staging, new(release, package));
            return null;
        }

        return new(release, package);
    }

    internal string? UpdateStagingDirectorySafe()
    {
        try { return UpdateStagingDirectory(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or SecurityException)
        { return null; }
    }

    internal void EnsureUpdateDataOutsideInstallation()
    {
        LauncherPaths.EnsureDataOutsideInstallation(LauncherPaths.DataDir);
        var settings = readSettings();
        foreach (string path in new[] { settings.GameDir, settings.DeployRoot, settings.ShaderRoot, settings.Saves.Dir, settings.Saves.BackupDir }
                     .Concat(settings.Installed.Values.Select(port => port.PortDir)))
        {
            if (Path.IsPathFullyQualified(path))
                LauncherPaths.EnsureDataOutsideInstallation(path);
        }
    }

    internal static bool HasCustomUpdateRoot() =>
        Environment.GetEnvironmentVariable("LAUNCHER_UPDATE_DATA_DIR") is { } root && Path.IsPathFullyQualified(root);

    internal static string? DefaultUpdateStagingDirectory()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.IsPathFullyQualified(local)
            ? Path.Combine(local, "Ramirinko", UpdateTrustConfiguration.Compiled.StagingProductDirectory, "Updates", "staging")
            : null;
    }

    internal string UpdateStagingDirectory()
    {
        EnsureUpdateDataOutsideInstallation();
        string? configured = Environment.GetEnvironmentVariable("LAUNCHER_UPDATE_DATA_DIR");
        string staging = configured is not null && Path.IsPathFullyQualified(configured)
            ? Path.Combine(Path.GetFullPath(configured), "staging")
            : DefaultUpdateStagingDirectory() ?? throw new IOException("The local update staging directory is unavailable.");
        EnsureUpdatePath(staging);
        Directory.CreateDirectory(staging);
        EnsureUpdatePath(staging);
        return staging;
    }

    private static void EnsureUpdatePath(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            if (!Directory.Exists(current) && !File.Exists(current))
                continue;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Update staging cannot use a reparse point.");
        }
    }
}
