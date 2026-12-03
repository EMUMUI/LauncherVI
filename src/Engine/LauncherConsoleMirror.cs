using System.Diagnostics;
using System.Text;

namespace LauncherVI.Engine;

/// <summary>
/// 日志模式的「镜像控制台」。
/// <para>
/// 子进程的 stdout/stderr 必须重定向，启动器才能解析着色器/游戏自己的进度行；
/// 一旦重定向，子进程自己就没有控制台窗口可看。所以这里另起一个带控制台窗口的进程，
/// 把启动器读到的每一行原样转发过去 —— 窗口里能实时看到输出，启动器那边的进度解析也不受影响。
/// </para>
/// <para>
/// 独立进程还有个好处：用户关掉这个窗口只会结束镜像进程，启动器本身不会被带走。
/// 控制台窗口由系统托管：Win11 把 Windows Terminal 设成默认终端时就是 Terminal 标签页，
/// 否则就是普通控制台窗口。
/// </para>
/// </summary>
internal sealed class LauncherConsoleMirror : IDisposable
{
    private readonly Process _process;
    private readonly object _gate = new();
    private bool _closed;

    private LauncherConsoleMirror(Process process) => _process = process;

    /// <summary>启动镜像控制台；拿不到就返回 null（调用方按「没有窗口」继续跑）。</summary>
    internal static LauncherConsoleMirror? Start(string title)
    {
        // 首选自带的小回显程序：逐行 Flush，Terminal 托管下也是实时的。
        // 退路是 cmd 内置的 findstr：窗口外观没问题，但它走 C 运行库缓冲，
        // 控制台被 Terminal 托管时可能攒一块才刷一次 —— 能显示，只是不一定逐行。
        foreach (var (fileName, arguments) in Candidates(title))
        {
            try
            {
                var info = new ProcessStartInfo(fileName)
                {
                    UseShellExecute = false,
                    // false = 给它自己一个控制台窗口；stdout/stderr 不重定向，输出才看得见。
                    CreateNoWindow = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false,
                    StandardInputEncoding = new UTF8Encoding(false),
                };
                foreach (string argument in arguments)
                    info.ArgumentList.Add(argument);
                Process? process = Process.Start(info);
                if (process is not null)
                    return new LauncherConsoleMirror(process);
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException
                                              or PlatformNotSupportedException or UnauthorizedAccessException)
            {
                LauncherLog.Write("theme", $"镜像控制台 {Path.GetFileName(fileName)} 起不来：{error.Message}");
            }
        }

        return null;
    }

    private static IEnumerable<(string FileName, string[] Arguments)> Candidates(string title)
    {
        string host = Path.Combine(AppContext.BaseDirectory, "LauncherVI.ConsoleHost.exe");
        if (File.Exists(host))
            yield return (host, [title]);

        string? cmd = LauncherProcess.SystemTool("cmd.exe");
        if (cmd is not null)
        {
            yield return (cmd, ["/c", "chcp 65001>nul & findstr \".*\""]);
        }
    }

    /// <summary>把一行转发到镜像窗口；窗口被用户关掉之后就静默放弃。</summary>
    internal void Write(string line)
    {
        lock (_gate)
        {
            if (_closed)
                return;
            try
            {
                _process.StandardInput.WriteLine(line);
                _process.StandardInput.Flush();
            }
            catch (Exception error) when (error is IOException or InvalidOperationException
                                              or ObjectDisposedException or System.ComponentModel.Win32Exception)
            {
                _closed = true;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed)
                return;
            _closed = true;
            try { _process.StandardInput.Close(); } catch (Exception) { }
            try
            {
                if (!_process.WaitForExit(1500))
                    _process.Kill(true);
            }
            catch (Exception) { }
            finally
            {
                _process.Dispose();
            }
        }
    }
}
