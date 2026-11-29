using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace LauncherVI;

public sealed partial class MainWindow
{
    private const uint SizeMessage = 0x0005;
    private const uint WindowPositionChangedMessage = 0x0047;
    private const uint DisplayChangeMessage = 0x007E;
    private const uint NonClientDoubleClickMessage = 0x00A3;
    private const uint SystemCommandMessage = 0x0112;
    private const uint SizingMessage = 0x0214;
    private const uint EnterSizeMoveMessage = 0x0231;
    private const uint ExitSizeMoveMessage = 0x0232;
    private const uint DpiChangedMessage = 0x02E0;
    private const nuint SizeRestored = 0;
    private const nuint SystemCommandMaximize = 0xF030;
    private const nuint HitTestCaption = 2;
    private const nuint HitTestMaximizeButton = 9;
    private const uint MonitorDefaultToNearest = 2;

    private AppearanceAspectRatio? _appliedWindowRatio;
    private bool _windowRatioNeedsFit;
    private bool _windowRatioFitQueued;
    private bool _windowInSizeMove;
    private bool _maximizeRefreshQueued;
    private LauncherWindowRect? _windowDragStart;
    private bool? _lastReportedMaximizeAllowed;

    private bool IsMaximizeAllowed => _lastReportedMaximizeAllowed == true;

    private static int RatioHeight(AppearanceAspectRatio ratio) =>
        ratio == AppearanceAspectRatio.Ratio16x10 ? 10 : 9;

    private void ApplyWindowRatio()
    {
        var ratio = _appearance.WindowRatio;
        if (_appliedWindowRatio == ratio || AppWindow.Presenter is not OverlappedPresenter presenter)
            return;

        bool firstApply = !_appliedWindowRatio.HasValue;
        var bounds = ReadWindowRect();
        bool restored = presenter.State == OverlappedPresenterState.Restored;
        _appliedWindowRatio = ratio;
        _windowRatioNeedsFit = !restored;
        presenter.PreferredMinimumWidth = LauncherWindowGeometry.MinimumWidth;
        presenter.PreferredMinimumHeight = LauncherWindowGeometry.MinimumHeight(RatioHeight(ratio));
        if (restored)
            FitWindowRatio(bounds, firstApply ? LauncherWindowGeometry.MinimumWidth : bounds.Width);

        RefreshMaximizeEligibility();
    }

    private void RefreshMaximizeEligibility()
    {
        if (_closed || AppWindow.Presenter is not OverlappedPresenter presenter)
            return;

        bool allowed = IsCurrentMonitorRatioCompatible();
        if (presenter.IsMaximizable != allowed)
            presenter.IsMaximizable = allowed;

        if (_lastReportedMaximizeAllowed != allowed)
        {
            _lastReportedMaximizeAllowed = allowed;
            OnMaximizeAllowedChanged(allowed);
        }

        if (!allowed && presenter.State == OverlappedPresenterState.Maximized)
        {
            _windowRatioNeedsFit = true;
            presenter.Restore();
            QueueWindowRatioFit();
        }
    }

    partial void OnMaximizeAllowedChanged(bool allowed);

    private bool IsCurrentMonitorRatioCompatible()
    {
        if (!TryGetSizingMonitor(out var info))
            return false;

        var bounds = info.MonitorArea.ToGeometry();
        return LauncherWindowGeometry.IsCompatibleMonitor(bounds.Width, bounds.Height);
    }

    // Call before DefSubclassProc so a denied command never reaches the default handler.
    private bool ShouldSuppressMaximize(uint message, nuint wParam)
    {
        if (!_appliedWindowRatio.HasValue)
            return false;

        if (message == SystemCommandMessage && (wParam & 0xFFF0) == SystemCommandMaximize)
            return !IsCurrentMonitorRatioCompatible();

        // A double-click on an already maximized caption is a restore, not a maximize.
        return message == NonClientDoubleClickMessage &&
            wParam is HitTestCaption or HitTestMaximizeButton &&
            AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored } &&
            !IsCurrentMonitorRatioCompatible();
    }

    private bool TryConstrainSizing(uint message, nuint edge, nint rectangle)
    {
        if (_appliedWindowRatio is not { } ratio)
            return false;

        switch (message)
        {
            case SizingMessage when rectangle != 0 && edge >= 1 && edge <= 8:
                var proposed = Marshal.PtrToStructure<SizingRect>(rectangle).ToGeometry();
                var anchor = _windowInSizeMove ? (_windowDragStart ??= proposed) : proposed;
                var constrained = LauncherWindowGeometry.ConstrainDrag(proposed, anchor,
                    (LauncherSizingEdge)edge, RatioHeight(ratio));
                Marshal.StructureToPtr(new SizingRect(constrained), rectangle, false);
                return true;

            case EnterSizeMoveMessage:
                _windowInSizeMove = true;
                _windowDragStart = ReadWindowRect();
                break;

            case ExitSizeMoveMessage:
                _windowInSizeMove = false;
                _windowDragStart = null;
                QueueWindowRatioFit();
                QueueMaximizeEligibilityRefresh();
                break;

            case DpiChangedMessage:
                _windowDragStart = null;
                _windowRatioNeedsFit = true;
                QueueWindowRatioFit();
                QueueMaximizeEligibilityRefresh();
                break;

            case DisplayChangeMessage:
            case WindowPositionChangedMessage:
            case SizeMessage:
                if (message == SizeMessage && edge == SizeRestored)
                    QueueWindowRatioFit();
                QueueMaximizeEligibilityRefresh();
                break;
        }

        return false;
    }

    private void QueueMaximizeEligibilityRefresh()
    {
        if (_closed || _maximizeRefreshQueued)
            return;

        _maximizeRefreshQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _maximizeRefreshQueued = false;
            RefreshMaximizeEligibility();
        });
    }

    private void QueueWindowRatioFit()
    {
        if (_closed || _windowInSizeMove || !_windowRatioNeedsFit || _windowRatioFitQueued)
            return;

        _windowRatioFitQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _windowRatioFitQueued = false;
            if (_closed || _windowInSizeMove || !_windowRatioNeedsFit ||
                AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored })
                return;

            _windowRatioNeedsFit = false;
            var bounds = ReadWindowRect();
            FitWindowRatio(bounds, bounds.Width);
        });
    }

    private void FitWindowRatio(LauncherWindowRect bounds, int desiredWidth)
    {
        if (_appliedWindowRatio is not { } ratio)
            return;

        LauncherWindowRect? workArea = TryGetSizingMonitor(out var info) ? info.WorkArea.ToGeometry() : null;
        var fit = LauncherWindowGeometry.FitWidth(bounds, workArea, desiredWidth, RatioHeight(ratio));
        if (fit != ReadWindowRect())
            AppWindow.MoveAndResize(new RectInt32(fit.Left, fit.Top, fit.Width, fit.Height));
    }

    private bool TryGetSizingMonitor(out SizingMonitorInfo info)
    {
        info = new SizingMonitorInfo { Size = (uint)Marshal.SizeOf<SizingMonitorInfo>() };
        var monitor = MonitorFromWindow(_appearanceHwnd, MonitorDefaultToNearest);
        return monitor != 0 && GetMonitorInfoW(monitor, ref info);
    }

    private LauncherWindowRect ReadWindowRect()
    {
        if (GetWindowRect(_appearanceHwnd, out var rect))
            return rect.ToGeometry();

        var position = AppWindow.Position;
        var size = AppWindow.Size;
        return new(position.X, position.Y, position.X + size.Width, position.Y + size.Height);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SizingRect
    {
        public int Left, Top, Right, Bottom;

        public SizingRect(LauncherWindowRect bounds) => (Left, Top, Right, Bottom) =
            (bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);

        public readonly LauncherWindowRect ToGeometry() => new(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SizingMonitorInfo
    {
        public uint Size;
        public SizingRect MonitorArea;
        public SizingRect WorkArea;
        public uint Flags;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out SizingRect rectangle);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref SizingMonitorInfo info);
}
