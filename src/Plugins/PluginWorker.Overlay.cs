using LauncherVI.Engine;
using LauncherVI.Plugins;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace LauncherVI;

internal sealed partial class PluginWorker
{
    private sealed record Area(double Width, double Height, double Scale, double X, double Y, double W, double H);
    private sealed record OverlayFrame(UiNode Body, bool Visible, bool Interactive, string? Sound,
        int Horizontal, int Vertical);

    private Area? _pendingArea;
    private OverlayProxy? _overlay;

    private void Resize(object? sender, OverlayGeometryChangedEventArgs args)
    {
        var r = args.AnchorRect;
        var area = new Area(args.Width, args.Height, args.RasterScale, r.X, r.Y, r.Width, r.Height);
        if (Interlocked.Exchange(ref _pendingArea, area) == null) Notify(new("geometry"));
    }

    private sealed class OverlayProxy(PluginWorker owner) : IOverlaySurfaceProvider
    {
        private OverlayFrame? _frame;
        private IOverlayContext? _context;
        private Border? _root;

        public FrameworkElement? CreateOverlay(IOverlayContext context)
        {
            Detach();
            if (_frame == null || owner.Lifetime.IsCancellationRequested) return null;
            _context = context;
            context.GeometryChanged += owner.Resize;
            _root = new Border();
            Update(_frame);
            return _root;
        }

        internal void Update(OverlayFrame frame)
        {
            _frame = frame;
            if (_context is not { } context || _root is not { } root) return;
            var renderer = new UiNodeRenderer(context.Brush, new UiNodeRenderOptions
            {
                Command = (id, arg) =>
                {
                    if (ReferenceEquals(root, _root) && ReferenceEquals(frame, _frame) && frame.Interactive && frame.Visible)
                        owner.TryExecuteCommand(id, arg);
                }
            });
            root.Child = renderer.Render(frame.Body);
            if (Enum.IsDefined((HorizontalAlignment)frame.Horizontal))
                root.HorizontalAlignment = (HorizontalAlignment)frame.Horizontal;
            if (Enum.IsDefined((VerticalAlignment)frame.Vertical))
                root.VerticalAlignment = (VerticalAlignment)frame.Vertical;
            context.SetHitTestVisible(frame.Interactive);
            context.SetOverlayVisible(frame.Visible);
            if (!string.IsNullOrWhiteSpace(frame.Sound)) context.PlaySound(frame.Sound);
        }

        internal void Detach()
        {
            if (_context != null) _context.GeometryChanged -= owner.Resize;
            _context = null;
            _root = null;
        }
    }

    private sealed class RemoteOverlay(WorkerHost host) : IOverlayContext
    {
        private OverlayGeometryChangedEventArgs _area = new();
        internal bool Interactive;
        internal bool Visible = true;
        internal string? Sound;
        public string Language => host.Language;
        public string Text(string key) => host.Text(key);
        public ILauncherInfo Launcher => host.Launcher;
        public IPluginSettings Settings => host.Settings;
        public IPluginLog Log => host.Log;
        public IHostWindowState Window => host.Window;
        public string DataDirectory => LauncherPaths.DataDir;
        public Brush Brush(string key) => new SolidColorBrush(host.Theme.Current.ColorOf(key));
        public double Width => _area.Width;
        public double Height => _area.Height;
        public Rect AnchorRect => _area.AnchorRect;
        public event EventHandler<OverlayGeometryChangedEventArgs>? GeometryChanged;
        public void SetHitTestVisible(bool visible) => Interactive = visible;
        public void SetOverlayVisible(bool visible) => Visible = visible;
        public void PlaySound(string actionId) => Sound = actionId;

        internal void Resize(Area area)
        {
            _area = new OverlayGeometryChangedEventArgs
            {
                Width = area.Width, Height = area.Height, RasterScale = area.Scale,
                AnchorRect = new Rect(area.X, area.Y, area.W, area.H)
            };
            GeometryChanged?.Invoke(this, _area);
        }
    }

    private sealed partial class NativeViews
    {
#if MODULE_FAULT_TESTS
        private Window? _probeWindow;

        private static bool HasInput(DependencyObject element)
        {
            if (element is TextBox) return true;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
                if (HasInput(VisualTreeHelper.GetChild(element, i))) return true;
            return false;
        }
#endif
        private RemoteOverlay? _context;
        private FrameworkElement? _root;

        internal OverlayFrame? RenderOverlay(IOverlaySurfaceProvider provider, WorkerHost host, Area? area) =>
            Invoke<OverlayFrame?>(() =>
            {
                if (_context == null)
                {
                    _context = new RemoteOverlay(host);
                    _root = provider.CreateOverlay(_context);
                }
                if (_root == null) return null;
                if (area != null) _context.Resize(area);
#if MODULE_FAULT_TESTS
                if (host.Http is IObservable<CancellationToken> && Environment.GetEnvironmentVariable("LAUNCHER_VI_PROBE_DANMAKU") == "1")
                {
                    if (_probeWindow == null)
                    {
                        _probeWindow = new Window { Content = new Grid { Children = { _root } } };
                        _probeWindow.AppWindow.Move(new Windows.Graphics.PointInt32(-30000, -30000));
                        _probeWindow.AppWindow.Show(false);
                        _root.SizeChanged += (_, e) =>
                        {
                            if (e.NewSize.Width > 0 && e.NewSize.Height > 0 && _root.XamlRoot != null && HasInput(_root))
                                System.IO.File.WriteAllText(System.IO.Path.Combine(LauncherPaths.DataDir, "danmaku-layout"),
                                    Environment.ProcessId.ToString());
                        };
                    }
                    if (area is { Width: > 0, Height: > 0 })
                    {
                        _probeWindow.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)area.Width, (int)area.Height));
                        _root.UpdateLayout();
                    }
                    return new(new UiNode { Kind = UiNodeKindName.Text, Text = "Danmaku probe" }, true, false, null, 0, 0);
                }
#endif
                var sound = _context.Sound;
                _context.Sound = null;
                return new(Capture(_root), _context.Visible && _root.Visibility == Visibility.Visible,
                    _context.Interactive, sound, (int)_root.HorizontalAlignment, (int)_root.VerticalAlignment);
            });
    }
}
