using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LauncherVI.Updates;

if (args is ["--health-probe", ..])
{
    string[] protocolArgs = ["--launchervi-health-v1", .. args.Skip(1)];
    return await UpdateHealthReporter.ReportIfRequestedAsync(protocolArgs) ? 0 : 2;
}

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: SharedUpdaterChecks <dist-directory>");
    return 2;
}

string dist = Path.GetFullPath(args[0]);
string scratch = Path.Combine(Path.GetDirectoryName(dist)!, ".shared-updater-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);
try
{
    await CheckPublishedHelper(dist, scratch);
    await CheckTransaction(scratch);
    Console.WriteLine("PASS: published helper payload, independent self-contained startup, occupied-file directory swap, production health protocol, and production rollback");
    return 0;
}
finally
{
    try { Directory.Delete(scratch, recursive: true); }
    catch (IOException error) { Console.Error.WriteLine($"Temporary test directory remains at {scratch}: {error.Message}"); }
}

static async Task CheckPublishedHelper(string dist, string scratch)
{
    string helper = Path.Combine(dist, "LauncherVI.UpdateHelper.exe");
    string manifest = Path.Combine(dist, "LauncherVI.UpdateHelper.files");
    Require(File.Exists(helper), "dist does not contain LauncherVI.UpdateHelper.exe");
    Require(File.Exists(manifest), "dist does not contain LauncherVI.UpdateHelper.files");

    string[] paths = File.ReadAllLines(manifest).Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
    Require(paths.Length > 0, "empty helper payload manifest");
    Require(paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() == paths.Length, "helper file manifest has duplicate paths");
    foreach (string relative in paths)
    {
        Require(!Path.IsPathRooted(relative) && !relative.Split(['/', '\\']).Any(part => part is ".." or ""),
            $"helper manifest contains a non-relative or unsafe path: {relative}");
        string fullPath = Path.GetFullPath(Path.Combine(dist, relative));
        Require(fullPath.StartsWith(Path.TrimEndingDirectorySeparator(dist) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            $"helper manifest path escapes dist: {relative}");
        Require(File.Exists(fullPath), $"helper manifest dependency is missing: {relative}");
    }
    foreach (string required in new[] { "LauncherVI.UpdateHelper.exe", "LauncherVI.UpdateHelper.dll", "LauncherVI.UpdateHelper.deps.json",
                 "LauncherVI.UpdateHelper.runtimeconfig.json", "LauncherVI.Updates.dll", "hostfxr.dll", "hostpolicy.dll", "coreclr.dll", "System.Private.CoreLib.dll" })
        Require(paths.Contains(required, StringComparer.OrdinalIgnoreCase), $"helper manifest omits required private runtime file: {required}");

    string install = Path.Combine(scratch, "staging-source");
    Directory.CreateDirectory(install);
    foreach (string relative in paths)
    {
        string destination = Path.Combine(install, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(Path.Combine(dist, relative), destination);
    }
    File.Copy(Path.Combine(dist, "LauncherVI.UpdateHelper.files"), Path.Combine(install, "LauncherVI.UpdateHelper.files"));
    using FileStream heldInstallRuntime = new(Path.Combine(install, "coreclr.dll"), FileMode.Open, FileAccess.Read, FileShare.Read);
    string runtimeRoot = UpdateHelperStaging.GetRuntimeRoot(install);
    string stagingParent = Path.Combine(runtimeRoot, "staging");
    UpdateHelperStaging staged = await UpdateHelperStaging.CreateAsync(install, stagingParent);
    Require(staged.Files.Count == paths.Length, "production staging copied a different number of files than the manifest");
    foreach (string relative in paths)
        Require(File.Exists(Path.Combine(staged.DirectoryPath, relative)), $"production staging omitted {relative}");
    string isolatedRoot = staged.DirectoryPath;
    var start = new ProcessStartInfo(staged.HelperExecutablePath)
        { UseShellExecute = false, WorkingDirectory = isolatedRoot, CreateNoWindow = true };
    start.Environment["DOTNET_ROOT"] = scratch;
    start.Environment["DOTNET_ROOT_X64"] = scratch;
    using Process process = Process.Start(start) ?? throw new Exception("Published helper did not start.");
    Require(process.WaitForExit(15000), "published helper did not exit after invalid-args self-test");
    Require(process.ExitCode == 64, $"published helper invalid-args exit was {process.ExitCode}, expected 64");
    UpdateHelperStaging.CleanupAfterUse(stagingParent, staged.DirectoryPath, "helper-");
    Require(!Directory.Exists(staged.DirectoryPath), "production staging did not clean after helper exit");
}

static async Task CheckTransaction(string scratch)
{
    using RSA signingKey = RSA.Create(2048);
    Uri primary = new("https://primary.invalid/api/launcher/updates/stable/latest");
    Uri mirror = new("https://mirror.invalid/api/launcher/updates/stable/latest");
    byte[] package = MakeZip();
    byte[] body = JsonSerializer.SerializeToUtf8Bytes(new
    {
        schema = 1, version = "0.1.1.1", channel = "stable", packageFile = "LauncherVI-0.1.1.1.zip",
        sizeBytes = package.Length, sha256 = Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant(),
        publishedAt = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture)
    });
    byte[] envelope = JsonSerializer.SerializeToUtf8Bytes(new
    {
        payload = Convert.ToBase64String(body),
        signature = Convert.ToBase64String(signingKey.SignData(body, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
    });
    using var updater = new UpdateFeedClient(new NoNetworkHandler(), signingKey.ExportSubjectPublicKeyInfoPem(), "stable", [primary, mirror]);
    UpdateRelease release = updater.VerifyConfiguredEnvelope(envelope, primary);
    string packagePath = Path.Combine(scratch, release.PackageFile);
    await File.WriteAllBytesAsync(packagePath, package);

    string install = Path.Combine(scratch, "install-copy");
    Directory.CreateDirectory(install);
    string stagingParent = Path.Combine(UpdateHelperStaging.GetRuntimeRoot(install), "staging");
    await File.WriteAllTextAsync(Path.Combine(install, "LauncherVI.exe"), "old-launcher");
    await File.WriteAllTextAsync(Path.Combine(install, "coreclr.dll"), "old-runtime");
    string oldExe = Path.Combine(install, "LauncherVI.exe");
    string backup = await updater.ApplyZipAsync(release, packagePath, install, "0.1.1.0",
        (path, token) => ProductionHealthProbe(path, token, shouldConfirm: true));
    Require(await File.ReadAllTextAsync(oldExe) == "new-launcher", "transaction did not replace LauncherVI.exe");
    Require(await File.ReadAllTextAsync(Path.Combine(install, "coreclr.dll")) == "new-runtime", "transaction did not replace the occupied runtime file");
    Require(await File.ReadAllTextAsync(Path.Combine(backup, "LauncherVI.exe")) == "old-launcher", "success did not retain the previous install tree");
    await File.WriteAllTextAsync(oldExe, "rollback-source");
    UpdateHelperStaging stagedForRollback = await UpdateHelperStaging.CreateAsync(Path.Combine(scratch, "staging-source"), stagingParent);
    FileStream activeLock = UpdateHelperStaging.OpenActiveLock(stagedForRollback.DirectoryPath);
    Directory.SetLastWriteTimeUtc(stagedForRollback.DirectoryPath, DateTime.UtcNow.AddMinutes(-20));
    await Reject<InvalidOperationException>(() => updater.ApplyZipAsync(release, packagePath, install, "0.1.1.0",
        (path, token) => ProductionHealthProbe(path, token, shouldConfirm: false)));
    Require(await File.ReadAllTextAsync(oldExe) == "rollback-source", "failed health confirmation did not restore the original install");
    UpdateHelperStaging.CleanupStale(stagingParent, "helper-", TimeSpan.FromMinutes(10));
    Require(Directory.Exists(stagedForRollback.DirectoryPath), "stale cleanup removed a helper tree with an active lock");
    activeLock.Dispose();
    UpdateHelperStaging.CleanupAfterUse(stagingParent, stagedForRollback.DirectoryPath, "helper-");
    Require(!Directory.Exists(stagedForRollback.DirectoryPath), "stale cleanup did not remove helper staging after releasing its lock");
}

static async Task<bool> ProductionHealthProbe(string install, CancellationToken cancellationToken, bool shouldConfirm)
{
    string pipeName = "LauncherVI-" + Guid.NewGuid().ToString("N");
    string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    string version = "0.1.1.1";
    using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
    string probe = Environment.ProcessPath ?? throw new Exception("Test harness apphost path is unavailable.");
    using Process child = Process.Start(new ProcessStartInfo(probe)
    {
        UseShellExecute = false, WorkingDirectory = install,
        ArgumentList = { "--health-probe", pipeName, nonce, version }
    }) ?? throw new Exception("Could not start no-UI health probe.");
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    timeout.CancelAfter(TimeSpan.FromSeconds(10));
    await pipe.WaitForConnectionAsync(timeout.Token);
    byte[] line = await ReadLine(pipe, 2048, timeout.Token);
    using JsonDocument request = JsonDocument.Parse(line);
    JsonElement message = request.RootElement;
    Require(message.GetProperty("protocol").GetInt32() == 1 && message.GetProperty("nonce").GetString() == nonce
        && message.GetProperty("version").GetString() == version && message.GetProperty("processId").GetInt32() == child.Id,
        "production health reporter sent an invalid handshake");
    await pipe.WriteAsync(Encoding.ASCII.GetBytes(shouldConfirm ? "READY\n" : "REJECT\n"), timeout.Token);
    await pipe.FlushAsync(timeout.Token);
    await child.WaitForExitAsync(timeout.Token);
    return shouldConfirm && child.ExitCode == 0;
}

static async Task<byte[]> ReadLine(Stream stream, int limit, CancellationToken cancellationToken)
{
    using var output = new MemoryStream();
    byte[] one = new byte[1];
    while (output.Length < limit)
    {
        int count = await stream.ReadAsync(one, cancellationToken);
        if (count == 0) throw new EndOfStreamException();
        if (one[0] == (byte)'\n') return output.ToArray();
        output.WriteByte(one[0]);
    }
    throw new InvalidDataException("Health probe line exceeds limit.");
}

static byte[] MakeZip()
{
    using var memory = new MemoryStream();
    using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
    {
        Add(archive, "LauncherVI.exe", "new-launcher");
        Add(archive, "coreclr.dll", "new-runtime");
    }
    return memory.ToArray();
}

static void Add(ZipArchive archive, string name, string contents)
{
    using Stream output = archive.CreateEntry(name).Open();
    output.Write(Encoding.UTF8.GetBytes(contents));
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static async Task Reject<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

sealed class NoNetworkHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => throw new InvalidOperationException("The shared updater test must not access the network.");
}
