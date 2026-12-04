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

    foreach (var (ext, expectedKind) in new[]
             {
                 ("saves.zip", "zip"),
                 ("saves.7z", "7z"),
                 ("saves.rar", "rar"),
                 ("saves.tar", "tar"),
                 ("saves.tar.gz", "tar.gz"),
                 ("saves.tgz", "tar.gz"),
                 ("saves.tar.bz2", "tar.bz2"),
                 ("saves.tbz2", "tar.bz2"),
                 ("saves.tar.xz", "tar.xz"),
                 ("saves.txz", "tar.xz"),
                 ("saves.tar.zst", "tar.zst"),
                 ("saves.tzst", "tar.zst"),
                 ("saves.cab", "cab"),
                 ("saves.iso", "iso"),
             })
    {
        Check(LauncherArchive.KindOf(ext) == expectedKind && LauncherArchive.IsExtractable(ext),
            $"recognize mainstream archive format {ext} -> {expectedKind}");
    }

    string sourceDir = Path.Combine(root, "pack-src");
    Directory.CreateDirectory(sourceDir);
    await File.WriteAllTextAsync(Path.Combine(sourceDir, "slot.txt"), "archive payload");
    string tarTool = LauncherProcess.SystemTool("tar.exe") ?? "tar";
    foreach (var (fileName, flag) in new[]
             {
                 ("pack.tar.bz2", "-cjf"),
                 ("pack.tar.xz", "-cJf"),
                 ("pack.tar.zst", "--zstd -cf"),
             })
    {
        string archivePath = Path.Combine(root, fileName);
        var tarArgs = flag.Split(' ', StringSplitOptions.RemoveEmptyEntries).Concat([archivePath, "-C", sourceDir, "slot.txt"]);
        using var pack = System.Diagnostics.Process.Start(LauncherProcess.StartInfo(tarTool, tarArgs));
        if (pack is not null)
        {
            await pack.WaitForExitAsync();
            if (pack.ExitCode == 0)
            {
                string outDir = Path.Combine(root, "out-" + fileName);
                await LauncherArchive.ExtractAsync(archivePath, outDir, null, CancellationToken.None);
                Check(await File.ReadAllTextAsync(Path.Combine(outDir, "slot.txt")) == "archive payload",
                    $"extract {fileName} via LauncherArchive");
            }
        }
    }

    Console.WriteLine($"PASS: {passed} engine operation checks");
}
finally
{
    LauncherPaths.DeleteTree(root);
}
