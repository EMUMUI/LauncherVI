using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;

namespace LauncherVI.Prereq;

/// <summary>
/// 运行环境补齐助手：安装器在装完文件之后调它一次。
/// 缺 .NET 8 桌面运行时或 Windows App Runtime 1.8 就多连接下载并静默安装；
/// 都齐了立刻退出（退出码 0），不打扰安装流程。
/// </summary>
internal static class Program
{
    private const string DesktopRuntimeUrl =
        "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/8.0.11/windowsdesktop-runtime-8.0.11-win-x64.exe";

    private const string AppRuntimeUrl =
        "https://aka.ms/windowsappsdk/1.8/latest/windowsappruntimeinstall-x64.exe";

    private const int Connections = 4;

    private static async Task<int> Main(string[] args)
    {
        bool quiet = args.Any(argument => argument.Equals("--quiet", StringComparison.OrdinalIgnoreCase));
        bool needsDesktop = !HasDesktopRuntime();
        bool needsAppRuntime = !HasAppRuntime();
        if (!needsDesktop && !needsAppRuntime)
            return 0;

        string work = Path.Combine(Path.GetTempPath(), "launcher-vi-prereq");
        Directory.CreateDirectory(work);
        try
        {
            if (needsDesktop)
            {
                string path = Path.Combine(work, "windowsdesktop-runtime-8-win-x64.exe");
                if (!quiet)
                    Console.WriteLine("正在下载 .NET 8 桌面运行时…");
                await DownloadAsync(DesktopRuntimeUrl, path).ConfigureAwait(false);
                await InstallAsync(path, "/install /quiet /norestart").ConfigureAwait(false);
            }

            if (needsAppRuntime)
            {
                string path = Path.Combine(work, "WindowsAppRuntimeInstall-x64.exe");
                if (!quiet)
                    Console.WriteLine("正在下载 Windows App Runtime 1.8…");
                await DownloadAsync(AppRuntimeUrl, path).ConfigureAwait(false);
                await InstallAsync(path, "--quiet").ConfigureAwait(false);
            }

            return 0;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException
                                          or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            if (!quiet)
                Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally
        {
            try
            {
                if (Directory.Exists(work))
                    Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
                // 临时目录清不掉不影响结果。
            }
        }
    }

    private static bool HasDesktopRuntime()
    {
        foreach (string root in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "dotnet"),
                 })
        {
            string shared = Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App");
            if (!Directory.Exists(shared))
                continue;

            foreach (string version in Directory.EnumerateDirectories(shared))
            {
                if (Path.GetFileName(version).StartsWith("8.", StringComparison.Ordinal))
                    return true;
            }
        }

        return false;
    }

    private static bool HasAppRuntime()
    {
        try
        {
            var manager = new Windows.Management.Deployment.PackageManager();
            foreach (var package in manager.FindPackagesForUser(string.Empty))
            {
                if (package.Id.Name.StartsWith("Microsoft.WindowsAppRuntime.1.8", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>多连接分块下载（服务端支持 Range 时），否则单流。</summary>
    private static async Task DownloadAsync(string url, string targetPath)
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LauncherVI.Prereq/0.1");

        long total;
        using (var probe = new HttpRequestMessage(HttpMethod.Get, url))
        {
            probe.Headers.Range = new RangeHeaderValue(0, 0);
            using var response = await http.SendAsync(probe, HttpCompletionOption.ResponseHeadersRead)
                .ConfigureAwait(false);
            var range = response.Content.Headers.ContentRange;
            if (response.StatusCode != System.Net.HttpStatusCode.PartialContent || range?.Length is not { } length)
            {
                await DownloadSingleAsync(http, url, targetPath).ConfigureAwait(false);
                return;
            }

            total = length;
        }

        int connections = (int)Math.Clamp(total / (4L * 1024 * 1024), 1, Connections);
        long chunk = total / connections;
        using var handle = File.OpenHandle(targetPath, FileMode.Create, FileAccess.Write, FileShare.None,
            FileOptions.Asynchronous);
        RandomAccess.SetLength(handle, total);

        async Task OneAsync(long start, long end)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new RangeHeaderValue(start, end);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            byte[] buffer = new byte[81920];
            long offset = start;
            int read;
            while ((read = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                if (offset + read - 1 > end)
                    read = (int)(end - offset + 1);

                await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, read), offset).ConfigureAwait(false);
                offset += read;
            }
        }

        var tasks = new List<Task>(connections);
        for (int index = 0; index < connections; index++)
        {
            long start = index * chunk;
            long end = index == connections - 1 ? total - 1 : start + chunk - 1;
            tasks.Add(OneAsync(start, end));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static async Task DownloadSingleAsync(HttpClient http, string url, string targetPath)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        await using var target = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None,
            81920, useAsync: true);
        await source.CopyToAsync(target).ConfigureAwait(false);
    }

    private static async Task InstallAsync(string installerPath, string arguments)
    {
        var start = new ProcessStartInfo(installerPath, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动安装程序。");
        await process.WaitForExitAsync().ConfigureAwait(false);
    }
}
