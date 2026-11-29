using System.Diagnostics;
using System.Security.Cryptography;

namespace LauncherVI.Updates;

public static class UpdateHelperLauncher
{
    public static async Task<Process> LaunchAsync(UpdateRelease release, string verifiedPackagePath, string installedVersion,
        CancellationToken cancellationToken = default)
    {
        if (!UpdateTrustConfiguration.Compiled.IsConfigured) throw new InvalidOperationException("The release has no approved embedded update trust profile.");
        if (!UpdateVersion.IsValid(installedVersion) || UpdateVersion.Compare(release.Version, installedVersion) <= 0)
            throw new InvalidOperationException("The update must be newer than the installed four-part numeric version.");
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the running launcher executable.");
        string install = Path.GetDirectoryName(Path.GetFullPath(executable))!;
        if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(executable), "LauncherVI.exe"))
            throw new InvalidOperationException("Self-update may only target the dedicated LauncherVI.exe installation directory.");
        UpdateInstallTransaction.EnsureNoReparsePoints(executable);
        if (!File.Exists(Path.Combine(install, "LauncherVI.exe"))) throw new DirectoryNotFoundException("Dedicated Launcher VI installation was not found.");

        string helperSource = Path.Combine(install, "LauncherVI.UpdateHelper.exe");
        UpdateInstallTransaction.EnsureNoReparsePoints(helperSource);
        var helperInfo = new FileInfo(helperSource);
        if (!helperInfo.Exists || helperInfo.Length is < 1 or > 150_000_000) throw new FileNotFoundException("Self-contained Update Helper is missing from the installation package.", helperSource);

        string packageSource = Path.GetFullPath(verifiedPackagePath);
        UpdateInstallTransaction.EnsureNoReparsePoints(packageSource);
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ramirinko", "LauncherVI", "Updates");
        Directory.CreateDirectory(root);
        UpdateInstallTransaction.EnsureNoReparsePoints(root);
        await using var helperStream = File.OpenRead(helperSource);
        string helperHash = Convert.ToHexString(await SHA256.HashDataAsync(helperStream, cancellationToken)).ToLowerInvariant();
        string helperDirectory = Path.Combine(root, "helpers", helperHash);
        Directory.CreateDirectory(helperDirectory);
        string helper = Path.Combine(helperDirectory, "LauncherVI.UpdateHelper.exe");
        if (!File.Exists(helper)) File.Copy(helperSource, helper, overwrite: false);

        string transaction = Path.Combine(root, "transactions", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(transaction);
        string package = Path.Combine(transaction, release.PackageFile);
        File.Copy(packageSource, package, overwrite: false);
        Process parent = Process.GetCurrentProcess();
        var request = new UpdateHelperRequest(1, install, installedVersion, release.FeedUri.AbsoluteUri,
            Convert.ToBase64String(release.ExportSignedManifest()), release.PackageFile,
            parent.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            parent.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        string requestPath = Path.Combine(transaction, "request.dpapi");
        byte[] protectedRequest = UpdateHelperProtocol.Protect(request);
        await using (var output = new FileStream(requestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            await output.WriteAsync(protectedRequest, cancellationToken);
            await output.FlushAsync(cancellationToken);
        }
        var start = new ProcessStartInfo(helper) { UseShellExecute = false, WorkingDirectory = root, CreateNoWindow = true };
        start.ArgumentList.Add("--request"); start.ArgumentList.Add(requestPath);
        start.ArgumentList.Add("--parent-pid"); start.ArgumentList.Add(request.ParentPid);
        start.ArgumentList.Add("--parent-start-utc-ticks"); start.ArgumentList.Add(request.ParentStartUtcTicks);
        try { return Process.Start(start) ?? throw new InvalidOperationException("Update Helper did not start."); }
        catch
        {
            try { Directory.Delete(transaction, recursive: true); } catch (IOException) { }
            throw;
        }
    }
}
