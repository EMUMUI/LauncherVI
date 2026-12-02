using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Text;

namespace LauncherVI.Engine;

/// <summary>
/// Archive extraction for release assets.
/// Zip is handled in managed code with explicit limits (entry count, expanded
/// size, path traversal, reparse points); tar/7z fall back to the bundled
/// Windows <c>tar.exe</c>, which also reads zip.
/// </summary>
internal static class LauncherArchive
{
    internal const int MaxEntries = 60_000;
    internal const long MaxExpandedBytes = 24L * 1024 * 1024 * 1024;

    internal static string KindOf(string? name)
    {
        string lower = (name ?? string.Empty).ToLowerInvariant();
        if (lower.EndsWith(".zip")) return "zip";
        if (lower.EndsWith(".7z")) return "7z";
        if (lower.EndsWith(".tar.gz") || lower.EndsWith(".tgz")) return "tar.gz";
        if (lower.EndsWith(".tar")) return "tar";
        if (lower.EndsWith(".exe") || lower.EndsWith(".msi")) return "installer";
        if (lower.EndsWith(".rar")) return "rar";
        return "other";
    }

    internal static bool IsExtractable(string? name) => KindOf(name) is "zip" or "7z" or "tar.gz" or "tar";

    /// <summary>
    /// Extract <paramref name="archive"/> into <paramref name="destination"/>.
    /// Returns the list of files written, relative to the destination.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> ExtractAsync(string archive, string destination,
        Action<string>? log, CancellationToken cancellation)
    {
        LauncherPaths.EnsureDir(destination);
        string kind = KindOf(archive);
        return kind switch
        {
            "zip" => await ExtractZipAsync(archive, destination, log, cancellation).ConfigureAwait(false),
            "7z" or "tar.gz" or "tar" => await ExtractWithTarAsync(archive, destination, log, cancellation).ConfigureAwait(false),
            _ => throw new NotSupportedException($"不支持的压缩格式：{Path.GetExtension(archive)}"),
        };
    }

    private static async Task<IReadOnlyList<string>> ExtractZipAsync(string archive, string destination,
        Action<string>? log, CancellationToken cancellation)
    {
        var written = new List<string>();
        long total = 0;
        int entries = 0;

        using var zip = ZipFile.OpenRead(archive);
        string root = Path.GetFullPath(destination);
        foreach (var entry in zip.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            entries += 1;
            if (entries > MaxEntries)
                throw new InvalidDataException($"压缩包条目超过上限（{MaxEntries}）");

            string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(relative))
                continue;

            string target;
            try
            {
                target = Path.GetFullPath(Path.Combine(root, relative));
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new InvalidDataException($"压缩包内路径无效：{entry.FullName}", error);
            }

            if (!LauncherPaths.IsInside(root, target))
                throw new InvalidDataException($"压缩包包含越界路径：{entry.FullName}");

            if (relative.EndsWith(Path.DirectorySeparatorChar) || entry.FullName.EndsWith('/'))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            total += entry.Length;
            if (total > MaxExpandedBytes)
                throw new InvalidDataException($"解压后体积超过上限（{LauncherPaths.FormatBytes(MaxExpandedBytes)}）");

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using (var input = entry.Open())
            await using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                await input.CopyToAsync(output, cancellation).ConfigureAwait(false);
            }

            // Clear the read-only / hidden attributes some publishers set on their assets.
            try
            {
                var info = new FileInfo(target);
                if (info.Attributes.HasFlag(FileAttributes.ReadOnly))
                    info.Attributes &= ~FileAttributes.ReadOnly;
            }
            catch (IOException) { }

            written.Add(Path.GetRelativePath(root, target));
        }

        log?.Invoke($"解压完成：{written.Count} 个文件");
        return written;
    }

    private static async Task<IReadOnlyList<string>> ExtractWithTarAsync(string archive, string destination,
        Action<string>? log, CancellationToken cancellation)
    {
        string tar = LauncherProcess.SystemTool("tar.exe") ?? "tar";
        var result = await RunBoundedTarAsync(tar, ["-xf", archive, "-C", destination],
            destination, log, cancellation).ConfigureAwait(false);
        if (!result.Ok)
        {
            LauncherPaths.DeleteTree(destination);
            LauncherPaths.EnsureDir(destination);
            var retry = await RunBoundedTarAsync(tar, ["-xf", archive, "-C", destination, "--force-local"],
                destination, log, cancellation).ConfigureAwait(false);
            if (!retry.Ok)
                throw new InvalidOperationException($"解压失败：{LauncherProcess.FirstLine(retry.Combined)}");
        }

        var written = new List<string>();
        string root = Path.GetFullPath(destination);
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            string current = stack.Pop();
            try
            {
                foreach (string file in Directory.EnumerateFiles(current))
                {
                    written.Add(Path.GetRelativePath(root, file));
                    if (written.Count > MaxEntries)
                        break;
                }
                foreach (string dir in Directory.EnumerateDirectories(current))
                {
                    var info = new DirectoryInfo(dir);
                    if (!info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        stack.Push(dir);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
        log?.Invoke($"解压完成：{written.Count} 个文件");
        return written;
    }

    private static async Task<ProcessResult> RunBoundedTarAsync(string tar, IEnumerable<string> arguments,
        string destination, Action<string>? log, CancellationToken cancellation)
    {
        using var process = new Process
        {
            StartInfo = LauncherProcess.StartInfo(tar, arguments, destination),
            EnableRaisingEvents = true,
        };
        var output = new StringBuilder();
        var error = new StringBuilder();
        void Capture(StringBuilder target, string? line)
        {
            if (line is null)
                return;
            target.AppendLine(line);
            log?.Invoke(line);
        }

        process.OutputDataReceived += (_, args) => Capture(output, args.Data);
        process.ErrorDataReceived += (_, args) => Capture(error, args.Data);
        try
        {
            if (!process.Start())
                return new ProcessResult(-1, string.Empty, "无法启动解压程序");
        }
        catch (Exception startError) when (startError is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new ProcessResult(-1, string.Empty, startError.Message);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        attempt.CancelAfter(TimeSpan.FromMinutes(10));
        var wait = process.WaitForExitAsync(attempt.Token);
        try
        {
            while (!wait.IsCompleted)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), attempt.Token).ConfigureAwait(false);
                if (!wait.IsCompleted)
                    EnsureExtractedTreeWithinLimits(destination);
            }
            await wait.ConfigureAwait(false);
            EnsureExtractedTreeWithinLimits(destination);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            LauncherJob.KillTree(process);
            throw new InvalidOperationException("解压超过 10 分钟，已停止");
        }
        catch
        {
            LauncherJob.KillTree(process);
            throw;
        }
        finally
        {
            if (!process.HasExited)
                LauncherJob.KillTree(process);
        }

        process.WaitForExit();
        return new ProcessResult(process.ExitCode, output.ToString(), error.ToString());
    }

    private static void EnsureExtractedTreeWithinLimits(string root)
    {
        var (entries, bytes) = MeasureExtractedTree(root);
        if (entries > MaxEntries)
            throw new InvalidDataException($"压缩包条目超过上限（{MaxEntries}）");
        if (bytes > MaxExpandedBytes)
            throw new InvalidDataException($"解压后体积超过上限（{LauncherPaths.FormatBytes(MaxExpandedBytes)}）");
    }

    private static (int Entries, long Bytes) MeasureExtractedTree(string root)
    {
        int entries = 0;
        long bytes = 0;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            foreach (string file in Directory.EnumerateFiles(current))
            {
                entries += 1;
                var info = new FileInfo(file);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException($"压缩包包含重解析文件：{file}");
                if (info.Length > MaxExpandedBytes - bytes)
                    return (entries, MaxExpandedBytes + 1);
                bytes += info.Length;
                if (entries > MaxEntries || bytes > MaxExpandedBytes)
                    return (entries, bytes);
            }

            foreach (string directory in Directory.EnumerateDirectories(current))
            {
                entries += 1;
                var info = new DirectoryInfo(directory);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException($"压缩包包含重解析目录：{directory}");
                if (entries > MaxEntries)
                    return (entries, bytes);
                pending.Push(directory);
            }
        }
        return (entries, bytes);
    }

    /// <summary>
    /// When an archive wraps everything in one folder, treat that folder as the root.
    /// Returns the directory the caller should treat as the port root.
    /// </summary>
    internal static string ResolvePortRoot(string extractedDir, IReadOnlyList<string> files)
    {
        if (files.Count == 0)
            return extractedDir;

        var firstSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in files)
        {
            int index = file.IndexOf(Path.DirectorySeparatorChar);
            if (index <= 0)
                return extractedDir;
            firstSegments.Add(file[..index]);
            if (firstSegments.Count > 1)
                return extractedDir;
        }

        if (firstSegments.Count != 1)
            return extractedDir;

        string only = Path.Combine(extractedDir, firstSegments.First());
        return Directory.Exists(only) ? only : extractedDir;
    }
}
