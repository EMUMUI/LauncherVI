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
    private sealed record PanelAction(long Revision, long Generation, string Kind, int Delta = 0, long Layout = 0);
    private sealed record HitBox(double X, double Y, double W, double H, string Label);
    private sealed record GroupPicker(HitBox Box, string Labels, int Selected);
    private sealed record StylePart(string Id, HitBox Box, bool? Checked);
    private sealed record PanelState(long Generation, HitBox? History, HitBox? Style, HitBox? Open, double Offset, GroupPicker? Group, StylePart[] Styles, long Layout, HistoryRow[] Rows, long ListVersion, HitBox? Clear);

    private sealed partial class NativeViews
    {
        private Button? _history, _style;
        private Border? _panel;
        private ComboBox? _group;
        private long _panelGeneration;
        private long _styleLayout;
        private StylePart[] _styles = [];
        private Control[] _targets = [];

        private static IEnumerable<Control> StyleControls(UIElement node)
        {
            if (node.Visibility != Visibility.Visible) yield break;
            if (node is Panel panel)
            {
                foreach (var child in panel.Children)
                    foreach (var target in StyleControls(child))
                        yield return target;
            }
            else if (node is Button or CheckBox && node is Control { IsEnabled: true } control)
            {
                string id = AutomationProperties.GetAutomationId(control);
                if (id.StartsWith("DanmakuColor_", StringComparison.Ordinal) ||
                    id.StartsWith("DanmakuBadge_", StringComparison.Ordinal) ||
                    id is "DanmakuUseAccount" or "DanmakuSponsorFollowCheck")
                    yield return control;
            }
        }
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
                _group = null;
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
            GroupPicker? group = null;
            if (panel?.Child is ScrollViewer viewport)
            {
                _group ??= FindPart(panel, "DanmakuGroupTagCombo") as ComboBox;
                if (_group is { IsEnabled: true, Items.Count: 9 } combo && Bounds(combo) is { } box &&
                    Bounds(viewport) is { } view && box.Y >= view.Y - 1 && box.Y + box.H <= view.Y + view.H + 1)
                {
                    var labels = string.Join("\n", combo.Items.Cast<ComboBoxItem>().Select(item => item.Content.ToString()));
                    group = new(box, labels, combo.SelectedIndex);
                }
            }
            if (panel?.Child is ScrollViewer { Content: UIElement content } scroll && Bounds(scroll) is { } clip)
            {
                var parts = new List<StylePart>();
                var targets = new List<Control>();
                foreach (var control in StyleControls(content).Take(64))
                {
                    if (Bounds(control) is not { } hit || hit.Y < clip.Y - 1 ||
                        hit.Y + hit.H > clip.Y + clip.H + 1) continue;
                    parts.Add(new(AutomationProperties.GetAutomationId(control), hit, (control as CheckBox)?.IsChecked));
                    targets.Add(control);
                }
                if (!_styles.SequenceEqual(parts) || !_targets.SequenceEqual(targets))
                {
                    _styleLayout++;
                    _styles = parts.ToArray();
                    _targets = targets.ToArray();
                }
            }
            else if (_targets.Length != 0)
            {
                _styleLayout++;
                _styles = [];
                _targets = [];
            }
            ReadHistory(Bounds);
            bool expanded = _dock?.Visibility == Visibility.Visible && panel == null;
            return new(_panelGeneration, expanded ? Bounds(_history) : null, expanded ? Bounds(_style) : null, Bounds(panel), PanelScroll?.VerticalOffset ?? 0, group, _styles, _styleLayout, _rows, _listVersion, expanded ? ClearBounds(Bounds, root) : null);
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
            else if (action.Kind is "quote" or "like" or "clear") HandleHistory(action, state);
            else if (action.Kind == "group" && action.Delta is >= 0 and <= 8 && state.Group != null && _group != null)
                _group.SelectedIndex = action.Delta;
            else if (action.Kind == "preference" && action.Layout == _styleLayout &&
                (uint)action.Delta < (uint)_targets.Length)
            {
                var target = _targets[action.Delta];
                if (target is CheckBox check) check.IsChecked = check.IsChecked != true;
                else if (target is Button swatch) ((IInvokeProvider)new ButtonAutomationPeer(swatch)).Invoke();
            }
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
    internal void ReplayPanel(object tag) => Notify(new("danmaku.panel", Panel: (PanelAction)tag));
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
            var picker = new LauncherComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                MinWidth = 0, MinHeight = 0, FontSize = 12, Visibility = Visibility.Collapsed
            };
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedIndex is >= 0 and <= 8) Dispatch(picker, picker.SelectedIndex);
            };
            panel.Children.Add(picker);
            AddHistory(panel, shield);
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
            var picker = (ComboBox)panel.Children[8];
            picker.Tag = null;
            if (state?.Group is { Selected: >= 0 and <= 8 } group && group.Labels.Split('\n') is { Length: 9 } labels)
            {
                if (picker.ItemsSource is not string[] current || !current.SequenceEqual(labels))
                    picker.ItemsSource = labels;
                if (picker.SelectedIndex != group.Selected && !picker.IsDropDownOpen)
                    picker.SelectedIndex = group.Selected;
                Place(8, group.Box, "group");
            }
            else
            {
                picker.IsDropDownOpen = false;
                picker.Visibility = Visibility.Collapsed;
            }
            UpdateHistory(panel, state, revision);
            int count = Math.Min(64, state?.Styles.Length ?? 0);
            for (int i = 0; i < count; i++)
            {
                if (panel.Children.Count == 11 + i)
                {
                    var button = new Button { Opacity = 0, MinWidth = 0, MinHeight = 0,
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
                    PanelAction? pressed = null;
                    button.PointerEntered += (_, _) => pressed = null;
                    button.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(
                        (_, _) => pressed = button.Tag as PanelAction), true);
                    button.Click += (_, _) =>
                    {
                        if (button.Tag is PanelAction action && (pressed == null || pressed == action) &&
                            action.Revision == owner._revision && ReferenceEquals(_root?.Child, panel) &&
                            !owner.Lifetime.IsCancellationRequested)
                            owner.Notify(new("danmaku.panel", Panel: action));
                        pressed = null;
                    };
                    button.PointerWheelChanged += (_, e) =>
                    {
                        if (((Border)panel.Children[7]).Tag is PanelAction action && ReferenceEquals(_root?.Child, panel))
                            owner.Notify(new("danmaku.panel", Panel: action with { Delta = e.GetCurrentPoint(button).Properties.MouseWheelDelta }));
                        e.Handled = true;
                    };
                    panel.Children.Add(button);
                }
                var part = state!.Styles[i];
                Place(11 + i, part.Box, "preference");
                var element = (Button)panel.Children[11 + i];
                if (element.Tag is PanelAction currentAction)
                    element.Tag = currentAction with { Delta = i, Layout = state.Layout };
                AutomationProperties.SetAutomationId(element, part.Id);
            }
            for (int i = 11 + count; i < panel.Children.Count; i++) Place(i, null, "");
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
