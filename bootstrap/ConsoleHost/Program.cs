using System.IO.Pipes;
using System.Text;

namespace LauncherVI.ConsoleHost;

/// <summary>
/// 日志模式的镜像控制台。
/// <para>
/// 启动器会把子进程（着色器编译、游戏、端口）的 stdout/stderr 读下来送去解析进度，
/// 这些输出就没法再落到子进程自己的窗口里。所以启动器另起本程序，把读到的每一行转发过来，
/// 本程序逐行写到自己的控制台窗口 —— 用户能看到实时输出，启动器的进度解析也不受影响。
/// </para>
/// <para>
/// 输入来源用位置参数：第一个是管道名，写 <c>-</c> 表示直接读 stdin（经典控制台窗口时用，
/// 启动器把 stdin 重定向成管道）；第二个可选，是窗口标题。
/// 刻意不用 <c>--xxx</c>：经 <c>wt.exe</c> 启动时带破折号的参数会被 Windows Terminal
/// 当成它自己的选项解析掉，最后整串被当作可执行文件名（0x800700C1）。
/// </para>
/// <para>
/// 为什么不用 Windows 自带的 findstr / more：控制台被托管时子进程 stdout 是管道，
/// C 运行库会整块缓冲，窗口要攒够一块才刷一次，做不到逐行实时。只有显式 Flush 才行。
/// </para>
/// </summary>
internal static class Program
{
    private static readonly UTF8Encoding Utf8 = new(false);

    private static int Main(string[] args)
    {
        string pipeName = args.Length > 0 ? args[0] : "-";
        string? title = args.Length > 1 ? args[1] : null;

        try
        {
            // 启动器写进来的是 UTF-8，而 Console.In/Out 默认按控制台代码页（中文机器 936）来，
            // 不显式钉住就是乱码。OutputEncoding 顺带把控制台代码页切成 65001，画面才是对的。
            Console.InputEncoding = Utf8;
            Console.OutputEncoding = Utf8;
            if (!string.IsNullOrEmpty(title))
            {
                try { Console.Title = title; } catch (IOException) { } catch (PlatformNotSupportedException) { }
            }

            using TextReader input = pipeName is "-" or ""
                ? new StreamReader(Console.OpenStandardInput(), Utf8, false, 4096)
                : ConnectPipe(pipeName);

            string? mirrorLog = Environment.GetEnvironmentVariable("LAUNCHER_VI_MIRROR_LOG");
            using var output = new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = false };
            while (input.ReadLine() is { } line)
            {
                output.WriteLine(line);
                // 逐行刷：不 flush 的话窗口里会攒够一块缓冲区才更新。
                output.Flush();
                if (!string.IsNullOrEmpty(mirrorLog))
                {
                    try { File.AppendAllText(mirrorLog, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}"); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }

            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or TimeoutException)
        {
            // 窗口被用户关掉、或管道那头断了，安静退出即可。
            return 1;
        }
    }

    /// <summary>连启动器那边的管道；连不上就等一会儿（Terminal 起进程比启动器慢）。</summary>
    private static StreamReader ConnectPipe(string pipeName)
    {
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.In, PipeOptions.None);
        try
        {
            pipe.Connect(10000);
        }
        catch (TimeoutException)
        {
            pipe.Dispose();
            throw;
        }

        // 管道由 StreamReader 一并处置：读到 EOF（启动器那头关了）就结束循环。
        return new StreamReader(pipe, Utf8, false, 4096);
    }
}
