using Microsoft.UI.Xaml;

namespace LauncherVI;

/// <summary>
/// 窗口最小化时把主题画布停掉，声音照常放。
/// <para>
/// 主题场景是一个铺满整窗、每帧都在变的 WebView2 画布。最小化之后它照样在渲染，
/// DWM 也照样为它做合成 —— 实测启动器开着时 dwm 从 27% 涨到 68%。所以最小化就把整个
/// 场景层折叠起来（从合成树里摘出去），恢复时再放回来。
/// </para>
/// <para>
/// 只在最小化时停，切到后台/失焦不停 —— 那样画面会在用户点别处时莫名其妙冻住。
/// 音频是独立的 MediaPlayer，不受这里影响：最小化时只剩音乐在放。
/// </para>
/// <para>
/// 折叠/恢复本身挂在 VisibilityChanged 上，但那个事件是配对的：漏掉一次「恢复」
/// 场景层就永远折叠着，WebView 一直报 document.hidden，渲染器时间轴停在 0。
/// 所以除了事件之外，窗口激活、尺寸恢复非零时再幂等地对一遍可见性。
/// </para>
/// </summary>
public sealed partial class MainWindow
{
    private bool _renderSuspendWired;
    private bool _themeSurfaceSuspended;

    /// <summary>装好最小化暂停/恢复的钩子；重复调用无副作用。</summary>
    internal void WireRenderSuspension()
    {
        if (_renderSuspendWired)
            return;

        _renderSuspendWired = true;
        // AppWindow.Changed 的 DidVisibilityChange 在最小化时并不报给我们（实测没触发），
        // Window.VisibilityChanged 才是专门为这个状态开的。
        VisibilityChanged += (_, args) =>
        {
            Engine.LauncherLog.Write("theme", $"窗口可见性变化：visible={args.Visible}");
            SetThemeSurfaceSuspended(!args.Visible);
        };
        // 兜底二：窗口被激活说明它确实在屏幕上（最小化时不会走到这里），把场景层对一遍。
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated)
                EnsureThemeSurfaceVisible("窗口激活");
        };
        // 兜底三：布局从 0 恢复成真实尺寸时同理 —— 有些恢复路径只报尺寸不报可见性。
        Root.SizeChanged += (_, args) =>
        {
            if (args.NewSize.Width > 0 && args.NewSize.Height > 0)
                EnsureThemeSurfaceVisible("窗口尺寸恢复");
        };
        Engine.LauncherLog.Write("theme", "已装好最小化暂停钩子");
    }

    private void SetThemeSurfaceSuspended(bool suspended)
    {
        if (_themeSurfaceSuspended == suspended)
        {
            // 同值的「恢复」也要对一遍：这个事件漏报过一次，画面就永久冻住。
            if (!suspended)
                EnsureThemeSurfaceVisible("重复的恢复请求");
            return;
        }

        _themeSurfaceSuspended = suspended;
        ThemePlayback.SetSurfaceSuspended(suspended);
        Engine.LauncherLog.Write("theme",
            suspended ? "窗口最小化，已停止主题画布渲染（音乐继续）" : "窗口恢复，继续主题画布渲染");
    }

    /// <summary>把场景层拉回可见；真在最小化时不抢，折叠是有意的。</summary>
    private void EnsureThemeSurfaceVisible(string reason)
    {
        if (_closed || _themeSurfaceSuspended)
            return;
        ThemePlayback.EnsureSurfaceVisible(reason);
    }
}
