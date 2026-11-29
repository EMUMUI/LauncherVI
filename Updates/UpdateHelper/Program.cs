using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using LauncherVI.Updates;
using Microsoft.Win32.SafeHandles;

if (args.Length != 6 || args[0] != "--request" || args[2] != "--parent-pid" || args[4] != "--parent-start-utc-ticks"
    || !int.TryParse(args[3], out int parentPid) || parentPid <= 0 || !long.TryParse(args[5], out long parentTicks) || parentTicks <= 0)
    return 64;

try
{
    string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ramirinko", "LauncherVI", "Updates");
    UpdateInstallTransaction.EnsureNoReparsePoints(root);
    string requestFile = Path.GetFullPath(args[1]);
    string transactions = Path.GetFullPath(Path.Combine(root, "transactions")) + Path.DirectorySeparatorChar;
    if (!requestFile.StartsWith(transactions, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(requestFile) != "request.dpapi") return 64;
    UpdateInstallTransaction.EnsureNoReparsePoints(requestFile);
    byte[] protectedBytes = await File.ReadAllBytesAsync(requestFile);
    UpdateHelperRequest handoff = UpdateHelperProtocol.Unprotect(protectedBytes);
    if (handoff.ParentPid != parentPid.ToString(System.Globalization.CultureInfo.InvariantCulture)
        || handoff.ParentStartUtcTicks != parentTicks.ToString(System.Globalization.CultureInfo.InvariantCulture)) return 64;

    string transaction = Path.GetDirectoryName(requestFile)!;
    string package = Path.Combine(transaction, handoff.PackageFile);
    if (Path.GetFileName(package) != handoff.PackageFile) return 64;
    string install = Path.GetFullPath(handoff.InstallDirectory);
    string parentExecutable = Path.Combine(install, "LauncherVI.exe");
    if (!File.Exists(parentExecutable) || Path.GetFileName(install).Length == 0) return 64;
    UpdateInstallTransaction.EnsureNoReparsePoints(parentExecutable);
    using (Process parent = Process.GetProcessById(parentPid))
    {
        if (parent.StartTime.ToUniversalTime().Ticks != parentTicks || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(parent.MainModule?.FileName ?? string.Empty), parentExecutable)) return 64;
        using var exit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await parent.WaitForExitAsync(exit.Token);
    }

    string? oldFileVersion = FileVersionInfo.GetVersionInfo(parentExecutable).FileVersion;
    if (oldFileVersion is null || !UpdateVersion.IsValid(oldFileVersion) || oldFileVersion != handoff.InstalledVersion) return 64;
    byte[] envelope = Convert.FromBase64String(handoff.ManifestBase64);
    Uri feed = new(handoff.FeedUri, UriKind.Absolute);
    using var updater = new UpdateFeedClient();
    UpdateRelease release = updater.VerifyConfiguredEnvelope(envelope, feed);
    if (release.PackageFile != handoff.PackageFile || UpdateVersion.Compare(release.Version, handoff.InstalledVersion) <= 0) return 64;
    UpdateInstallTransaction.EnsureNoReparsePoints(package);

    var preservedFiles = new Dictionary<string, byte[]>();
    string appearance = Path.Combine(install, "appearance.json");
    if (File.Exists(appearance))
    {
        UpdateInstallTransaction.EnsureNoReparsePoints(appearance);
        var info = new FileInfo(appearance);
        if (info.Length > 1024 * 1024) return 65;
        preservedFiles.Add("appearance.json", await File.ReadAllBytesAsync(appearance));
    }

    await UpdateInstallTransaction.ApplyZipAsync(release, package, install,
        (directory, token) => ConfirmNewVersionAsync(directory, release.Version, token), CancellationToken.None, preservedFiles);
    try { Directory.Delete(transaction, recursive: true); } catch (IOException) { }
    return 0;
}
catch (OperationCanceledException) { return 70; }
catch (Exception error)
{
    Console.Error.WriteLine("Launcher VI update failed; the previous installation was restored when possible: " + error.GetType().Name);
    return 1;
}

static async Task<bool> ConfirmNewVersionAsync(string install, string version, CancellationToken cancellationToken)
{
    string exe = Path.Combine(install, "LauncherVI.exe");
    if (!StringComparer.Ordinal.Equals(FileVersionInfo.GetVersionInfo(exe).FileVersion, version)) return false;
    string pipeName = "LauncherVI-" + Guid.NewGuid().ToString("N");
    string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    timeout.CancelAfter(TimeSpan.FromSeconds(40));
    using Process child = Process.Start(new ProcessStartInfo(exe)
    {
        UseShellExecute = false,
        WorkingDirectory = install,
        ArgumentList = { "--launchervi-health-v1", pipeName, nonce, version },
    }) ?? throw new InvalidOperationException("Updated Launcher VI did not start.");
    bool confirmed = false;
    try
    {
        await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
        await pipe.WaitForConnectionAsync(timeout.Token);
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint clientPid) || clientPid != child.Id) return false;
        if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(child.MainModule?.FileName ?? string.Empty), exe)) return false;
        byte[] bytes = await ReadLineAsync(pipe, 2048, timeout.Token);
        using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 2 });
        JsonElement value = document.RootElement;
        if (value.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).SequenceEqual(["nonce", "processId", "protocol", "version"], StringComparer.Ordinal) is false) return false;
        if (value.GetProperty("protocol").GetInt32() != 1 || value.GetProperty("processId").GetInt32() != child.Id
            || value.GetProperty("version").GetString() != version || value.GetProperty("nonce").GetString() != nonce) return false;
        await pipe.WriteAsync("READY\n"u8.ToArray(), timeout.Token);
        await pipe.FlushAsync(timeout.Token);
        confirmed = true;
        return true;
    }
    catch (OperationCanceledException) { return false; }
    catch (IOException) { return false; }
    finally
    {
        if (!confirmed && !child.HasExited)
        {
            try { child.Kill(entireProcessTree: true); await child.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(8)).Token); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException) { }
        }
    }
}

static async Task<byte[]> ReadLineAsync(Stream stream, int limit, CancellationToken cancellationToken)
{
    using var buffer = new MemoryStream();
    byte[] one = new byte[1];
    while (buffer.Length < limit)
    {
        int count = await stream.ReadAsync(one, cancellationToken);
        if (count == 0) throw new IOException("Health client closed before completing its message.");
        if (one[0] == (byte)'\n') return buffer.ToArray();
        if (one[0] is < 0x20 or > 0x7e) throw new IOException("Health handshake is not ASCII JSON.");
        buffer.WriteByte(one[0]);
    }
    throw new IOException("Health handshake exceeds its size limit.");
}

[DllImport("kernel32.dll", SetLastError = true)]
static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);
