using System.Text;

namespace LauncherVI.ConsoleHost;

/// <summary>
/// 日志模式的镜像控制台。
/// <para>
/// 启动器会把子进程（着色器编译、游戏、端口）的 stdout/stderr 读下来送去解析进度，
/// 这些输出就没法再落到子进程自己的窗口里。所以启动器另起本程序，把读到的每一行转发到
/// 标准输入，本程序逐行写到自己的控制台窗口 —— 用户能看到实时输出，启动器的进度解析也不受影响。
/// </para>
/// <para>
/// 为什么要一个独立的 exe：Windows 自带的 findstr / more 这类工具在控制台被托管时
/// stdout 是管道，C 运行库会整块缓冲，窗口要很久才刷一次；只有显式 Flush 才能逐行实时。
/// 而 PowerShell 能满足实时，窗口样式又不是想要的。所以这里自己写一个最小实现。
/// </para>
/// </summary>
internal static class Program
{
    private static readonly UTF8Encoding Utf8 = new(false);

    private static int Main(string[] args)
    {
        try
        {
            // 启动器写进来的就是 UTF-8，而 Console.In 默认按控制台代码页（中文机器上是 936）解码，
            // 不解成乱码才怪。输入输出都显式钉成 UTF-8；OutputEncoding 同时会把控制台代码页
            // 切成 65001，这样窗口里显示的中文才是对的。
            Console.InputEncoding = Utf8;
            Console.OutputEncoding = Utf8;

            if (args.Length > 0)
            {
                try { Console.Title = args[0]; } catch (IOException) { } catch (PlatformNotSupportedException) { }
            }

            string? mirrorLog = Environment.GetEnvironmentVariable("LAUNCHER_VI_MIRROR_LOG");
            using var input = new StreamReader(Console.OpenStandardInput(), Utf8, false, 4096);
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
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            // 窗口被用户关掉时读 stdin 会抛，安静退出即可。
            return 1;
        }
    }
}
