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
        Engine.LauncherLog.Write("theme", "已装好最小化暂停钩子");
    }

    private void SetThemeSurfaceSuspended(bool suspended)
    {
        if (_themeSurfaceSuspended == suspended)
            return;

        _themeSurfaceSuspended = suspended;
        ThemePlayback.SetSurfaceSuspended(suspended);
        Engine.LauncherLog.Write("theme",
            suspended ? "窗口最小化，已停止主题画布渲染（音乐继续）" : "窗口恢复，继续主题画布渲染");
    }
}
