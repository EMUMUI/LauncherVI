using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LauncherVI.Boot;

/// <summary>
/// 安装程序：把内嵌的 app 包解到固定目录、建快捷方式、按需补运行时，然后启动。
/// <para>
/// 自身是单文件自包含的，所以不依赖 .NET 或 Windows App Runtime——正是它可能要补的两样。
/// 装完之后更新由启动器自己的更新器负责（替换安装目录里的文件）。
/// </para>
/// </summary>
internal static class Program
{
    private const string DesktopRuntimeUrl =
        "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/8.0.11/windowsdesktop-runtime-8.0.11-win-x64.exe";

    private const string AppRuntimeUrl =
        "https://aka.ms/windowsappsdk/1.8/latest/windowsappruntimeinstall-x64.exe";

    private const string MainExecutable = "LauncherVI.exe";
    private const string PayloadResource = "payload.zip";
    private const int Connections = 4;

    /// <summary>默认安装目录：%LOCALAPPDATA%\LauncherVI\app（与启动器的数据目录并列）。</summary>
    internal static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LauncherVI", "app");

    /// <summary>本次安装/启动使用的目录，由用户在目录选择框里定。</summary>
    internal static string InstallDirectory { get; private set; } = DefaultInstallDirectory;

    internal static string InstalledExecutable => Path.Combine(InstallDirectory, MainExecutable);

    private static string ChoiceFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LauncherVI", "install.json");

    /// <summary>读上次选的目录，没有就用默认值。</summary>
    internal static string LoadChosenDirectory()
    {
        try
        {
            if (File.Exists(ChoiceFile))
            {
                using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(ChoiceFile));
                if (document.RootElement.TryGetProperty("installDir", out var value) &&
                    value.GetString() is { Length: > 0 } stored)
                    return stored;
            }
        }
        catch (Exception error) when (error is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            // 读不出来就用默认目录。
        }

        return DefaultInstallDirectory;
    }

    /// <summary>记住这次选的目录，下次打开时预填。</summary>
    internal static void RememberDirectory(string directory)
    {
        InstallDirectory = directory;
        try
        {
            string folder = Path.GetDirectoryName(ChoiceFile)!;
            Directory.CreateDirectory(folder);
            File.WriteAllText(ChoiceFile,
                System.Text.Json.JsonSerializer.Serialize(new { installDir = directory }));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 记不住不影响安装。
        }
    }

    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        // 已装好且运行时齐备：直接启动，安装器只当个启动快捷方式用。
        InstallDirectory = LoadChosenDirectory();
        if (File.Exists(InstalledExecutable) && HasDesktopRuntime() && HasAppRuntime())
        {
            LaunchMain(InstalledExecutable);
            return;
        }

        // 选目录：默认上次的位置，用户取消就退出。
        using var picker = new FolderBrowserDialog
        {
            Description = "选择 Launcher VI 的安装位置（会在这里放程序文件）",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(InstallDirectory) ? InstallDirectory : DefaultInstallDirectory,
            ShowNewFolderButton = true,
        };
        if (picker.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(picker.SelectedPath))
            return;

        RememberDirectory(Path.Combine(picker.SelectedPath, "LauncherVI"));
        using var form = new BootForm(!HasDesktopRuntime(), !HasAppRuntime(), needsInstall: true);
        Application.Run(form);
    }

    internal static void LaunchMain(string executable)
    {
        try
        {
            Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory,
            });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show($"启动主程序失败：{error.Message}", "Launcher VI", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ---------------------------------------------------------------- 安装

    /// <summary>把内嵌的 payload.zip 解到安装目录。</summary>
    internal static async Task InstallPayloadAsync(IProgress<int> progress, CancellationToken token)
    {
        using Stream? resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResource);
        if (resource is null)
            throw new InvalidOperationException("安装包里没有内嵌的应用数据（payload.zip）。");

        string staging = Path.Combine(Path.GetTempPath(), $"launcher-vi-{Guid.NewGuid():N}.zip");
        try
        {
            await using (var file = new FileStream(staging, FileMode.Create, FileAccess.Write, FileShare.None,
                             81920, useAsync: true))
            {
                await resource.CopyToAsync(file, token).ConfigureAwait(false);
            }

            Directory.CreateDirectory(InstallDirectory);
            using var archive = ZipFile.OpenRead(staging);
            int total = archive.Entries.Count;
            for (int index = 0; index < total; index++)
            {
                token.ThrowIfCancellationRequested();
                var entry = archive.Entries[index];
                if (string.IsNullOrEmpty(entry.Name))
                    continue;

                string target = Path.GetFullPath(Path.Combine(InstallDirectory, entry.FullName));
                if (!target.StartsWith(Path.GetFullPath(InstallDirectory) + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"包内路径越界：{entry.FullName}");

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
                progress.Report((index + 1) * 100 / Math.Max(1, total));
            }
        }
        finally
        {
            try
            {
                if (File.Exists(staging))
                    File.Delete(staging);
            }
            catch (IOException)
            {
                // 临时文件删不掉不影响安装结果。
            }
        }
    }

    /// <summary>在桌面和开始菜单建快捷方式（拿不到 COM 就跳过，不算失败）。</summary>
    internal static void CreateShortcuts()
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
                return;

            dynamic shell = Activator.CreateInstance(shellType)!;
            foreach (string folder in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                         Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Launcher VI"),
                     })
            {
                if (string.IsNullOrEmpty(folder))
                    continue;

                Directory.CreateDirectory(folder);
                string link = Path.Combine(folder, "Launcher VI.lnk");
                dynamic shortcut = shell.CreateShortcut(link);
                shortcut.TargetPath = InstalledExecutable;
                shortcut.WorkingDirectory = InstallDirectory;
                shortcut.IconLocation = Path.Combine(InstallDirectory, "launcher-vi.ico");
                shortcut.Description = "Launcher VI";
                shortcut.Save();
            }
        }
        catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException
                                          or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException
                                          or ArgumentException or NotSupportedException)
        {
            // 快捷方式只是方便，失败了照样能装完。
        }
    }

    // ---------------------------------------------------------------- 运行时检测

    internal static bool HasDesktopRuntime()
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

    internal static bool HasAppRuntime()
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

    // ---------------------------------------------------------------- 下载与安装

    internal static async Task DownloadAsync(string url, string targetPath,
        IProgress<(long Received, long Total)> progress, CancellationToken token)
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LauncherVI.Setup/0.1");

        long total;
        bool ranged;
        using (var probe = new HttpRequestMessage(HttpMethod.Get, url))
        {
            probe.Headers.Range = new RangeHeaderValue(0, 0);
            using var response = await http.SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            var range = response.Content.Headers.ContentRange;
            ranged = response.StatusCode == System.Net.HttpStatusCode.PartialContent && range is { HasLength: true };
            total = ranged && range!.Length is { } length ? length : 0;
        }

        if (!ranged)
        {
            await DownloadSingleAsync(http, url, targetPath, total, progress, token).ConfigureAwait(false);
            return;
        }

        int connections = (int)Math.Clamp(total / (4L * 1024 * 1024), 1, Connections);
        long chunk = total / connections;
        using var handle = File.OpenHandle(targetPath, FileMode.Create, FileAccess.Write, FileShare.None,
            FileOptions.Asynchronous);
        RandomAccess.SetLength(handle, total);
        long received = 0;
        var gate = new object();

        async Task OneAsync(long start, long end)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new RangeHeaderValue(start, end);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            byte[] buffer = new byte[81920];
            long offset = start;
            int read;
            while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                if (offset + read - 1 > end)
                    read = (int)(end - offset + 1);

                await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, read), offset, token).ConfigureAwait(false);
                offset += read;
                long snapshot;
                lock (gate)
                {
                    received += read;
                    snapshot = received;
                }

                progress.Report((snapshot, total));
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
        progress.Report((total, total));
    }

    private static async Task DownloadSingleAsync(HttpClient http, string url, string targetPath, long total,
        IProgress<(long Received, long Total)> progress, CancellationToken token)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (total <= 0)
            total = response.Content.Headers.ContentLength ?? 0;
        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var target = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None,
            81920, useAsync: true);
        byte[] buffer = new byte[81920];
        long received = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            received += read;
            await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            progress.Report((received, total));
        }
    }

    internal static async Task<int> InstallAsync(string installerPath, string arguments, CancellationToken token)
    {
        var start = new ProcessStartInfo(installerPath, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动安装程序。");
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        return process.ExitCode;
    }

    internal static string DesktopRuntimeInstaller => DesktopRuntimeUrl;
    internal static string AppRuntimeInstaller => AppRuntimeUrl;
}