using LauncherVI.Updates;
using Microsoft.UI.Xaml;

namespace LauncherVI;

/// <summary>
/// 仅 Debug 构建存在的更新弹窗演示入口：签名更新源还没配好时，用它验证弹窗外观、
/// 「稍后」写入 SkippedTag 以及配色跟随主题。Release 构建里这段代码会被完全编译掉。
/// 触发方式：启动前设置环境变量 <c>LAUNCHER_UPDATE_DEMO=1</c>。
/// </summary>
public sealed partial class MainWindow
{
#if DEBUG
    private async Task RunUpdateDialogDemoIfRequestedAsync()
    {
        if (Environment.GetEnvironmentVariable("LAUNCHER_UPDATE_DEMO") != "1")
            return;

        await Task.Delay(TimeSpan.FromSeconds(4), _lifetime.Token).ConfigureAwait(true);
        if (_closed)
            return;

        // 不构造 UpdateRelease（它的构造函数在 Updates 程序集里是 internal）：
        // 演示只验证弹窗与「稍后」写入，安装路径由真实检查流程覆盖。
        using var action = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var sample = string.Join("\n", new[]
        {
            "## 0.1.0-alpha.2",
            "",
            "- 启动器自更新：发现新版本时弹窗显示更新日志，「立即安装」走签名校验 + helper 安装，",
            "  「稍后」只忽略当前版本。",
            "- 仓库面板：版本按构建日期排序，构建名显示为「2026-12-03 第3次构建」。",
            "- 弹窗统一接入主窗口调色板（背景 / 边框 / 标题 / 强调色），随暗色主题切换。",
            "",
            "> 这是 Debug 构建的演示文案，用来验证更新日志区域的滚动与排版。",
        });
        await ShowUpdateDialogAsync("9.9.9-demo", action, sample).ConfigureAwait(true);
    }
#endif
}
