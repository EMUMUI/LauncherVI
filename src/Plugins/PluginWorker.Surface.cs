using LauncherVI.Engine;
using LauncherVI.Plugins;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LauncherVI;

internal sealed partial class PluginWorker
{
    private sealed record SharedCard(string Plugin, string Id, string Title, string Glyph,
        double Width, double Height, bool HideHeader, UiNode? Body);
    private sealed record SurfaceInput(long Generation, double Width, double Height, SharedCard[] Cards, string[] Movables);
    private sealed record Offset(double X, double Y);
    private sealed record SurfaceFrame(long Generation, UiNode? Body, bool Interactive,
        Dictionary<string, Offset>? Positions = null);

    private SurfaceProxy? _surface;
    private SurfaceInput? _pendingSurface;

    internal static void DetachSurface(ISurfaceProvider? provider)
    {
        if (provider is SurfaceProxy proxy) proxy.Detach();
    }

    private sealed class SurfaceProxy(PluginWorker owner) : ISurfaceProvider
    {
        private ISurfaceContext? _context;
        private Border? _root;
        private long _generation;
        private bool _locked;

        public FrameworkElement CreateSurface(ISurfaceContext context)
        {
            Detach();
            _context = context;
            _root = new Border();
            RefreshWidgets();
            return _root;
        }

        public void RefreshWidgets()
        {
            if (_context is not { } context || owner.Lifetime.IsCancellationRequested) return;
            var cards = context.Widgets.Select(c => new SharedCard(c.PluginId, c.WidgetId, c.Title,
                c.Glyph, c.PreferredWidth, c.PreferredHeight, c.HideHeader, c.Body)).ToArray();
            var input = new SurfaceInput(++_generation, context.StageWidth, context.StageHeight, cards, context.Movables.Select(m => m.Id).ToArray());
            if (Interlocked.Exchange(ref owner._pendingSurface, input) == null)
                owner.Notify(new("surface"));
        }

        internal void Update(SurfaceFrame frame)
        {
            if (frame.Generation != _generation || _root is not { } root || _context is not { } context) return;
            if (frame.Body == null)
            {
                owner._plugin.SurfaceProvider = null;
                Detach();
                return;
            }
            var renderer = new UiNodeRenderer(context.Brush, new UiNodeRenderOptions
            {
                Command = (id, argument) =>
                {
                    if (ReferenceEquals(root, _root) && frame.Generation == _generation)
                        owner.TryExecuteCommand(id, argument);
                }
            });
            root.Child = renderer.Render(frame.Body);
            if (frame.Positions is { Count: > 0 } positions)
                foreach (var movable in context.Movables)
                    if (positions.TryGetValue(movable.Id, out var offset) &&
                        Math.Abs(offset.X) <= context.StageWidth && Math.Abs(offset.Y) <= context.StageHeight)
                        movable.Move?.Invoke(offset.X, offset.Y);
            if (_locked != !frame.Interactive)
            {
                _locked = !frame.Interactive;
                context.SetShellInteractive(frame.Interactive);
            }
        }

        internal void Detach()
        {
            var context = _context;
            _context = null;
            _root = null;
            if (_locked)
            {
                _locked = false;
                context?.SetShellInteractive(true);
            }
        }
    }

    private sealed class RemoteSurface(WorkerHost host) : ISurfaceContext
    {
        internal long Generation;
        internal bool Interactive = true;
        public Brush Brush(string key) => new SolidColorBrush(host.Theme.Current.ColorOf(key));
        public string Language => host.Language;
        public string Text(string key) => host.Text(key);
        public ILauncherInfo Launcher => host.Launcher;
        public IPluginSettings Settings => host.Settings;
        public IPluginLog Log => host.Log;
        public string DataDirectory => LauncherPaths.DataDir;
        public double StageWidth { get; private set; }
        public double StageHeight { get; private set; }
        public IReadOnlyList<HostWidgetContribution> Widgets { get; private set; } = [];
        public IReadOnlyList<HostMovableElement> Movables { get; private set; } = [];
        internal readonly Dictionary<string, Offset> Positions = [];
        public void SetShellInteractive(bool enabled) => Interactive = enabled;

        internal void Apply(SurfaceInput input)
        {
            Generation = input.Generation;
            StageWidth = input.Width;
            StageHeight = input.Height;
            if (Movables.Count == 0)
                Movables = input.Movables.Select(id => new HostMovableElement
                {
                    Id = id,
                    Move = (x, y) =>
                    {
                        if (Math.Abs(x) <= StageWidth && Math.Abs(y) <= StageHeight)
                            Positions[id] = new(x, y);
                    }
                }).ToArray();
            Widgets = input.Cards.Select(card => new HostWidgetContribution
            {
                PluginId = card.Plugin, WidgetId = card.Id, Title = card.Title, Glyph = card.Glyph,
                PreferredWidth = card.Width, PreferredHeight = card.Height,
                HideHeader = card.HideHeader, Body = card.Body
            }).ToArray();
        }
    }

    private sealed partial class NativeViews
    {
        private FrameworkElement? _stage;
        private RemoteSurface? _surfaceContext;

        internal SurfaceFrame RenderSurface(ISurfaceProvider provider, WorkerHost host, SurfaceInput? input)
        {
            if (input != null)
            {
                _surfaceContext ??= new RemoteSurface(host);
                _surfaceContext.Apply(input);
                if (_stage == null) _stage = provider.CreateSurface(_surfaceContext);
                else provider.RefreshWidgets();
            }
            if (_surfaceContext == null) return new(0, null, true);
            return new(_surfaceContext.Generation, _stage == null ? null : Capture(_stage), _surfaceContext.Interactive, new(_surfaceContext.Positions));
        }
    }
}
