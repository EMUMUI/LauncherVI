using System.Formats.Tar;
using System.IO.Compression;
using LauncherVI.Engine;

if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]))
    throw new ArgumentException("Pass an absolute temporary test directory on the project drive.");

string root = Path.GetFullPath(args[0]);
if (Directory.Exists(root))
    Directory.Delete(root, recursive: true);
Directory.CreateDirectory(root);
int passed = 0;

void Check(bool condition, string name)
{
    if (!condition)
        throw new InvalidOperationException("FAIL: " + name);
    passed += 1;
    Console.WriteLine("PASS: " + name);
}

try
{
    string port = Path.Combine(root, "ports", "owner_repo");
    string executable = Path.Combine(port, "runtime", "game.exe");
    Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
    await File.WriteAllTextAsync(executable, "inside");
    string outside = Path.Combine(root, "outside.exe");
    await File.WriteAllTextAsync(outside, "outside");

    Check(LauncherPaths.TryResolveFileInside(port, "runtime/game.exe", out var resolved) && resolved == executable,
        "resolve an existing executable beneath its deployment root");
    Check(!LauncherPaths.TryResolveFileInside(port, outside, out _) &&
          !LauncherPaths.TryResolveFileInside(port, "..\\..\\outside.exe", out _),
        "reject absolute and traversal executable paths outside the deployment root");

    string destination = Path.Combine(root, "replace-me");
    string staging = destination + ".staging";
    Directory.CreateDirectory(destination);
    await File.WriteAllTextAsync(Path.Combine(destination, "old.txt"), "old");
    Directory.CreateDirectory(staging);
    await File.WriteAllTextAsync(Path.Combine(staging, "new.txt"), "new");
    LauncherPaths.ReplaceDirectory(staging, destination);
    Check(!File.Exists(Path.Combine(destination, "old.txt")) &&
          await File.ReadAllTextAsync(Path.Combine(destination, "new.txt")) == "new",
        "replace a directory without merging stale files from the previous install");

    string zipPath = Path.Combine(root, "safe.zip");
    using (var file = File.Create(zipPath))
    using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
    {
        using var content = new StreamWriter(zip.CreateEntry("bin/game.exe").Open());
        content.Write("zip payload");
    }
    string zipOutput = Path.Combine(root, "zip-output");
    await LauncherArchive.ExtractAsync(zipPath, zipOutput, null, CancellationToken.None);
    Check(await File.ReadAllTextAsync(Path.Combine(zipOutput, "bin/game.exe")) == "zip payload",
        "extract a valid ZIP through the managed extractor");

    string traversalZip = Path.Combine(root, "traversal.zip");
    using (var file = File.Create(traversalZip))
    using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
    using (var content = new StreamWriter(zip.CreateEntry("../escaped.txt").Open()))
        content.Write("escape");
    bool rejected = false;
    try
    {
        await LauncherArchive.ExtractAsync(traversalZip, Path.Combine(root, "reject-output"), null,
            CancellationToken.None);
    }
    catch (InvalidDataException)
    {
        rejected = true;
    }
    Check(rejected && !File.Exists(Path.Combine(root, "escaped.txt")),
        "reject ZIP traversal before writing outside the extraction root");

    string tarPath = Path.Combine(root, "small.tar.gz");
    await using (var output = File.Create(tarPath))
    await using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize))
    using (var tar = new TarWriter(gzip))
    {
        tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "tar-file.txt")
        {
            DataStream = new MemoryStream("tar payload"u8.ToArray()),
        });
    }
    string tarOutput = Path.Combine(root, "tar-output");
    await LauncherArchive.ExtractAsync(tarPath, tarOutput, null, CancellationToken.None);
    Check(await File.ReadAllTextAsync(Path.Combine(tarOutput, "tar-file.txt")) == "tar payload",
        "extract a valid TAR.GZ through the bounded external extractor");

    Console.WriteLine($"PASS: {passed} engine operation checks");
}
finally
{
    LauncherPaths.DeleteTree(root);
}
