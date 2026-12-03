using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace LauncherVI.Prereq;

/// <summary>
/// 运行环境补齐助手：安装器在装完文件之后调它一次。
/// 缺什么补什么，全了立刻退出（退出码 0），不打扰安装流程。
/// <para>
/// 曾经只按包名前缀判断 Windows App Runtime，于是「装了个旧 1.8」的机器会被判定为已就绪，
/// 启动器起来后由 WinAppSDK 自己弹「Required components ... are missing」。
/// 现在按版本比，并且把决定能不能起的三块都查：框架包、DDLM、Main 包。
/// </para>
/// </summary>
internal static class Program
{
    private const string DesktopRuntimeUrl =
        "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/8.0.11/windowsdesktop-runtime-8.0.11-win-x64.exe";

    /// <summary>
    /// 按优先级尝试的下载地址，指向 1.8.260710 的运行库（2026-07-14，106,920,248 字节）。
    /// <para>
    /// 为什么不去追更新的包：官方 WindowsAppRuntimeInstall 看到框架包已经是更高版本
    /// （946 / 994）就直接跳过，Main 与 DDLM 留在 8000.921.1539.0 —— 于是「补了个寂寞，
    /// 装完照样弹窗」。SDK 已降到 1.8.260710003，下限就是这份安装包能装上的 921，
    /// 这条链才闭合。直链优先，<c>/latest</c> 兜底（它现在正好就指向这一版）。
    /// </para>
    /// </summary>
    private static readonly string[] AppRuntimeUrls =
    {
        "https://download.microsoft.com/download/712421b4-6f72-47fc-acb8-2ebf030b2260/WindowsAppRuntimeInstall-x64.exe",
        "https://aka.ms/windowsappsdk/1.8/latest/windowsappruntimeinstall-x64.exe",
    };

    private const string VcRedistUrl = "https://aka.ms/vs/17/release/vc_redist.x64.exe";

    /// <summary>
    /// 工程引用的 Microsoft.WindowsAppSDK 1.8.260804001 要求的运行时下限。
    /// 这个数字来自 WinAppSDK 自己弹的那个窗（"MSIX package version &gt;= 8000.946.1701.0"），
    /// 低于它的机器一定会被 bootstrapper 拦下。
    /// </summary>
    private static readonly Version AppRuntimeMinimum = new(8000, 921, 1539, 0);

    private const int Connections = 4;

    private static readonly StringBuilder Log = new();

    private static async Task<int> Main(string[] args)
    {
        bool quiet = args.Any(argument => argument.Equals("--quiet", StringComparison.OrdinalIgnoreCase));
        // 只体检不安装：安装器在补完之后用它复核，补不上就明确告诉用户，
        // 而不是让他装完启动、再被 WinAppSDK 的弹窗拦一次。
        bool checkOnly = args.Any(argument => argument.Equals("--check", StringComparison.OrdinalIgnoreCase));
        var missing = new List<string>();

        if (!HasDesktopRuntime())
            missing.Add("desktop");
        if (!HasAppRuntime(out string appRuntimeState))
            missing.Add("appruntime");
        Log.AppendLine($"Windows App Runtime：{appRuntimeState}");
        if (!HasVcRuntime())
            missing.Add("vc");

        Write($"缺失组件：{(missing.Count == 0 ? "无" : string.Join(", ", missing))}");
        if (checkOnly || missing.Count == 0)
        {
            Flush(quiet);
            return missing.Count == 0 ? 0 : 1;
        }

        string work = Path.Combine(Path.GetTempPath(), "launcher-vi-prereq");
        Directory.CreateDirectory(work);
        int failures = 0;
        try
        {
            if (missing.Contains("desktop"))
                failures += await EnsureAsync(DesktopRuntimeUrl, Path.Combine(work, "windowsdesktop-runtime-8-win-x64.exe"),
                    "/install /quiet /norestart", ".NET 8 桌面运行时", quiet).ConfigureAwait(false);

            if (missing.Contains("appruntime"))
            {
                int code = 1;
                foreach (string url in AppRuntimeUrls)
                {
                    code = await EnsureAsync(url, Path.Combine(work, "WindowsAppRuntimeInstall-x64.exe"),
                        "--quiet", "Windows App Runtime 1.8", quiet).ConfigureAwait(false);
                    // 记下用的是哪个地址：下次看日志就知道官方有没有又换包。
                    Write($"Windows App Runtime 安装（{url}）→ 退出码 {code}");
                    if (code == 0)
                        break;
                }

                failures += code;
                // 装完再验一次：以前装上但版本仍不够时会当成功放过去，用户下次启动又弹窗。
                if (HasAppRuntime(out string after))
                    Write("安装后复验：" + after);
                else
                    Write("安装后复验仍未满足：" + after);
            }

            if (missing.Contains("vc"))
                failures += await EnsureAsync(VcRedistUrl, Path.Combine(work, "vc_redist.x64.exe"),
                    "/install /quiet /norestart", "VC++ 2015-2022 运行库", quiet).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or HttpRequestException or InvalidOperationException
                                          or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            Log.AppendLine("异常：" + error);
            if (!quiet)
                Console.Error.WriteLine(error.Message);
            failures++;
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

        Write(failures == 0 ? "运行库补齐完成" : $"有 {failures} 项没装上");
        Flush(quiet);
        return failures == 0 ? 0 : 1;
    }

    private static async Task<int> EnsureAsync(string url, string path, string arguments, string name, bool quiet)
    {
        if (!quiet)
            Console.WriteLine($"正在下载 {name}…");
        Write("下载 " + url);

        // 已经下过就复用（安装器重复运行时省流量）。
        if (!File.Exists(path) || new FileInfo(path).Length < 1024 * 1024)
            await DownloadAsync(url, path).ConfigureAwait(false);

        (int exitCode, string output) = await InstallAsync(path, arguments).ConfigureAwait(false);
        Write($"安装 {name}：退出码 {exitCode}");
        if (exitCode != 0)
        {
            Log.AppendLine($"{name} 安装失败，输出：{output}");
            if (!quiet)
                Console.Error.WriteLine($"{name} 安装失败（退出码 {exitCode}）");
            return 1;
        }

        return 0;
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

    /// <summary>
    /// 能不能用，取决于三块同时在且版本够：
    /// <list type="bullet">
    /// <item><c>Microsoft.WindowsAppRuntime.1.8</c> 框架包</item>
    /// <item><c>Microsoft.WinAppRuntime.DDLM.&lt;版本&gt;-x64</c>（非打包进程靠它拿生命周期管理器）</item>
    /// <item><c>MicrosoftCorporationII.WinAppRuntime.Main.1.8</c></item>
    /// </list>
    /// 只查框架包名字前缀是不够的 —— 旧版本同样叫这个名字。
    /// </summary>
    private static bool HasAppRuntime(out string state)
    {
        bool framework = false, ddlm = false, main = false;
        var versions = new List<string>();
        try
        {
            var manager = new PackageManager();
            foreach (Package package in manager.FindPackagesForUser(string.Empty))
            {
                // 注意：Main 包的名字是 MicrosoftCorporationII.WinAppRuntime.Main.1.8，
                // 并不是以 "Microsoft." 开头，别在这里做统一前缀过滤，否则会误判成缺失。
                string name = package.Id.Name;
                Version version = ToVersion(package.Id.Version);
                if (name.StartsWith("Microsoft.WindowsAppRuntime.1.8", StringComparison.OrdinalIgnoreCase))
                {
                    versions.Add($"framework={version}");
                    framework |= version >= AppRuntimeMinimum;
                }
                else if (name.StartsWith("Microsoft.WinAppRuntime.DDLM.", StringComparison.OrdinalIgnoreCase))
                {
                    ddlm |= version >= AppRuntimeMinimum;
                }
                else if (name.StartsWith("MicrosoftCorporationII.WinAppRuntime.Main.1.8", StringComparison.OrdinalIgnoreCase))
                {
                    versions.Add($"main={version}");
                    main |= version >= AppRuntimeMinimum;
                }
            }
        }
        catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException
                                          or FileNotFoundException or System.Runtime.InteropServices.COMException)
        {
            // 查不出来就不要拦安装流程：让启动器自己的检查去提示。
            state = "查询失败，按已存在处理：" + error.Message;
            return true;
        }

        state = $"framework={framework} ddlm={ddlm} main={main} 需要的下限={AppRuntimeMinimum} 实际[{string.Join(", ", versions)}]";
        // Main 只用于部署/修复，bootstrapper 运行时不需要它；算进门禁会让「装了别的
        // 1.8 版本 Main」的机器被判成缺失、白白再下载一遍 100 MB。
        return framework && ddlm;
    }

    private static Version ToVersion(PackageVersion version) =>
        new(version.Major, version.Minor, version.Build, version.Revision);

    private static bool HasVcRuntime()
    {
        const string key = @"SOFTWARE\WOW6432Node\Microsoft\VisualStudio\14.0\VC\Runtimes\x64";
        try
        {
            using var opened = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key);
            return opened?.GetValue("Installed") is int installed && installed == 1;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException
                                          or IOException)
        {
            return true;
        }
    }

    private static void Write(string line)
    {
        Log.AppendLine($"{DateTime.Now:HH:mm:ss} {line}");
    }

    /// <summary>把结果写到 %LOCALAPPDATA%\LauncherVI\prereq.log —— 装机失败时才有据可查。</summary>
    private static void Flush(bool quiet)
    {
        if (!quiet)
            Console.WriteLine(Log.ToString());
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LauncherVI");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "prereq.log"), Log.ToString() + Environment.NewLine);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 写不出日志不影响安装。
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

    private static async Task<(int ExitCode, string Output)> InstallAsync(string installerPath, string arguments)
    {
        var start = new ProcessStartInfo(installerPath, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动安装程序。");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        string text = (await output.ConfigureAwait(false)) + (await error.ConfigureAwait(false));
        return (process.ExitCode, text.Length > 2000 ? text[^2000..] : text);
    }
}
