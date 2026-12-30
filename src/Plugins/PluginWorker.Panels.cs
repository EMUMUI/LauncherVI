using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace LauncherVI;

internal sealed partial class PluginWorker
{
    private sealed record PanelAction(long Revision, long Generation, string Kind, int Delta = 0);
    private sealed record HitBox(double X, double Y, double W, double H, string Label);
    private sealed record PanelState(long Generation, HitBox? History, HitBox? Style, HitBox? Open, double Offset);

    private sealed partial class NativeViews
    {
        private Button? _history, _style;
        private Border? _panel;
        private long _panelGeneration;
        private ScrollViewer? PanelScroll => _panel?.Child as ScrollViewer ??
            (_panel?.Child as StackPanel)?.Children.OfType<ScrollViewer>().FirstOrDefault();

        private PanelState ReadPanels(FrameworkElement root)
        {
            _history ??= FindPart(root, "DanmakuHistoryButton") as Button;
            _style ??= FindPart(root, "DanmakuStyleButton") as Button;
            var panel = (root as Canvas)?.Children.OfType<Border>().FirstOrDefault(b =>
                AutomationProperties.GetAutomationId(b) is "DanmakuPanelHistory" or "DanmakuPanelStyle");
            if (!ReferenceEquals(_panel, panel))
            {
                _panel = panel;
                _panelGeneration++;
            }
            HitBox? Bounds(FrameworkElement? part)
            {
                if (part is not { IsLoaded: true, Visibility: Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0 }
                    || part is Button { IsEnabled: false }) return null;
                var box = part.TransformToVisual(root).TransformBounds(new Rect(0, 0, part.ActualWidth, part.ActualHeight));
                return new(box.X, box.Y, box.Width, box.Height, part == panel
                    ? AutomationProperties.GetAutomationId(part) : AutomationProperties.GetName(part));
            }
            bool expanded = _dock?.Visibility == Visibility.Visible && panel == null;
            return new(_panelGeneration, expanded ? Bounds(_history) : null, expanded ? Bounds(_style) : null, Bounds(panel), PanelScroll?.VerticalOffset ?? 0);
        }

        private void DismissPanel()
        {
            if (_root != null && _root.Resources.TryGetValue("LauncherVI.Danmaku.Dismiss", out var close)
                && close is Action dismiss) dismiss();
        }

        internal void HandlePanel(PanelAction action)
        {
            if (!_visible || _root == null || _captureArea?.Revision != action.Revision) return;
            var state = ReadPanels(_root);
            if (state.Generation != action.Generation) return;
            if (action.Kind == "close" && state.Open != null) DismissPanel();
            else if (action.Kind == "scroll" && _panel != null)
            {
                var scroll = PanelScroll;
                if (scroll != null)
                    scroll.ChangeView(null, Math.Clamp(scroll.VerticalOffset - Math.Clamp(action.Delta, -600, 600),
                        0, scroll.ScrollableHeight), null, true);
            }
            else if (action.Kind == "history" && state.History != null || action.Kind == "style" && state.Style != null)
            {
                var button = action.Kind == "history" ? _history : _style;
                ((IInvokeProvider)new ButtonAutomationPeer(button!)).Invoke();
            }
        }
    }

#if MODULE_FAULT_TESTS
    internal double ProbePanelOffset { get; private set; }
    internal void ProbePanelAction(object tag, int delta = 0) =>
        Notify(new("danmaku.panel", Panel: ((PanelAction)tag) with { Delta = delta }));
#endif

    private sealed partial class OverlayProxy
    {
        private void AddPanels(Grid panel)
        {
            void Dispatch(FrameworkElement element, int delta = 0)
            {
                if (element.Tag is PanelAction action && action.Revision == owner._revision &&
                    ReferenceEquals(_root?.Child, panel) && !owner.Lifetime.IsCancellationRequested)
                    owner.Notify(new("danmaku.panel", Panel: action with { Delta = delta }));
            }
            foreach (var kind in new[] { "history", "style", "close" })
            {
                var button = new Button { Opacity = 0, Visibility = Visibility.Collapsed, MinWidth = 0, MinHeight = 0,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
                button.Click += (_, _) => Dispatch(button);
                if (kind == "close")
                {
                    button.HorizontalAlignment = HorizontalAlignment.Stretch;
                    button.VerticalAlignment = VerticalAlignment.Stretch;
                }
                panel.Children.Add(button);
            }
            var shield = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top };
            shield.PointerWheelChanged += (_, e) =>
            {
                Dispatch(shield, e.GetCurrentPoint(shield).Properties.MouseWheelDelta);
                e.Handled = true;
            };
            panel.Children.Add(shield);
        }

        private void UpdatePanels(Grid panel, PanelState? state, long revision)
        {
            void Place(int index, HitBox? box, string kind)
            {
                var element = (FrameworkElement)panel.Children[index];
                if (box is not { W: > 0 and <= 4096, H: > 0 and <= 4096 } || state == null)
                {
                    element.Tag = null;
                    element.Visibility = Visibility.Collapsed;
                    return;
                }
                if (kind != "close")
                {
                    element.Margin = new Thickness(box.X, box.Y, 0, 0);
                    element.Width = box.W;
                    element.Height = box.H;
                }
                element.Tag = new PanelAction(revision, state.Generation, kind);
                AutomationProperties.SetName(element, box.Label);
                element.Visibility = Visibility.Visible;
            }
            Place(4, state?.History, "history");
            Place(5, state?.Style, "style");
            Place(6, state?.Open, "close");
            Place(7, state?.Open, "scroll");
#if MODULE_FAULT_TESTS
            owner.ProbePanelOffset = state?.Offset ?? 0;
#endif
        }
    }
}
