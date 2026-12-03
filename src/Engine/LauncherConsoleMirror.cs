using System.Diagnostics;
using System.Text;

namespace LauncherVI.Engine;

/// <summary>
/// 日志模式的「镜像控制台」。
/// <para>
/// 子进程的 stdout/stderr 必须重定向，启动器才能解析着色器/游戏自己的进度行；
/// 一旦重定向，子进程自己就没有控制台窗口可看。所以这里另起一个带控制台窗口的
/// 轻量进程，把启动器读到的每一行原样转发过去 —— 窗口里能实时看到输出，
/// 启动器那边的进度解析也不受影响。
/// </para>
/// <para>
/// 独立进程还有个好处：用户关掉这个窗口只会结束镜像进程，启动器本身不会被带走。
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
        try
        {
            var info = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                // false = 给它自己一个控制台窗口；stdout/stderr 不重定向，输出才看得见。
                CreateNoWindow = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
                StandardInputEncoding = new UTF8Encoding(false),
            };
            info.ArgumentList.Add("-NoLogo");
            info.ArgumentList.Add("-NoProfile");
            info.ArgumentList.Add("-NonInteractive");
            info.ArgumentList.Add("-Command");
            info.ArgumentList.Add(MirrorScript(title));
            Process? process = Process.Start(info);
            return process is null ? null : new LauncherConsoleMirror(process);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException
                                          or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            LauncherLog.Write("theme", $"镜像控制台起不来：{error.Message}");
            return null;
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

    /// <summary>
    /// 逐行阻塞读 + 立刻 Flush：走管道时 PowerShell 的默认输出是会攒缓冲的，
    /// 那样窗口里要等很久才刷一次，就失去「实时」的意义了。
    /// </summary>
    private static string MirrorScript(string title)
    {
        string safeTitle = title.Replace("'", "''");
        return string.Join('\n',
            "$ErrorActionPreference='Continue'",
            $"try {{ $host.UI.RawUI.WindowTitle='{safeTitle}' }} catch {{}}",
            "[Console]::InputEncoding=[Text.Encoding]::UTF8",
            "$log=[Environment]::GetEnvironmentVariable('LAUNCHER_VI_MIRROR_LOG')",
            "$out=[Console]::Out",
            "while(($line=[Console]::In.ReadLine()) -ne $null){",
            "  $out.WriteLine($line)",
            "  $out.Flush()",
            "  if($log){ try { [IO.File]::AppendAllText($log,((Get-Date).ToString('HH:mm:ss.fff')+' '+$line+[Environment]::NewLine)) } catch {} }",
            "}");
    }
}
