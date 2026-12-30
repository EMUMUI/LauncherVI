using System.IO;
using System.Text.Json;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using System.IO.Compression;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace LauncherVI;

internal sealed partial class PluginWorker
{
    private sealed record Bubble(double X, double Y, double W, double H, string Label, bool Expanded, Draft? Input);
    private sealed record Draft(double X, double Y, double W, double H, string Placeholder, string Text,
        bool Enabled, bool ReadOnly, long Applied);

#if MODULE_FAULT_TESTS
    internal int PresentedFrames { get; private set; }
    internal static bool DraftMatches(TextBox editor, string expected) =>
        editor.Tag is Draft { Applied: > 0 } draft && draft.Text == expected && editor.Text == expected;
#endif

    private const int MaxDraft = 4096;
    private Request? _pendingDraft;

    private void QueueDraft(long sequence, string text)
    {
        var edit = new Request("danmaku.edit", sequence.ToString(), text);
        if (Interlocked.Exchange(ref _pendingDraft, edit) == null) Notify(new("draft.pending"));
    }

    internal void SetCaptureVisible(bool visible) => Notify(new("danmaku.visible", Active: visible));

    private const int MaxEdge = 2048;
    private const int MaxPacket = 360 * 1024;

    private sealed partial class WorkerHost
    {
        internal bool IsDanmaku => first.Danmaku;
        internal Task<bool> FrameAsync(long revision, int width, int height, byte[] image, Bubble? bubble) =>
            Send<bool>(new("danmaku.frame", revision.ToString(), width.ToString(), height.ToString(), JsonSerializer.Serialize(bubble), Image: image));
    }

    private sealed partial class NativeViews
    {
        private Area? _captureArea;

        private TextBox? _editor;
        private long _applied;

        private Draft? ReadDraft(FrameworkElement root)
        {
            _editor ??= FindPart(root, "DanmakuSendInput") as TextBox;
            if (_editor is not { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 } editor ||
                _dock?.Visibility != Visibility.Visible) return null;
            var box = editor.TransformToVisual(root).TransformBounds(new Rect(0, 0, editor.ActualWidth, editor.ActualHeight));
            editor.Opacity = 0;
            return new(box.X, box.Y, box.Width, box.Height, editor.PlaceholderText, editor.Text,
                editor.IsEnabled, editor.IsReadOnly, _applied);
        }

        internal void EditDraft(string id, string? text)
        {
            if (!long.TryParse(id, out long sequence) || sequence <= _applied) return;
            _applied = sequence;
            if (_editor is not { IsLoaded: true, IsEnabled: true, IsReadOnly: false } editor ||
                _dock?.Visibility != Visibility.Visible || text is null or { Length: > MaxDraft }) return;
            editor.Text = text;
            editor.SelectionStart = text.Length;
        }

        private Button? _bubble;
        private FrameworkElement? _dock;

        private static FrameworkElement? FindPart(DependencyObject root, string id)
        {
            if (root is FrameworkElement part && AutomationProperties.GetAutomationId(part) == id) return part;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (FindPart(VisualTreeHelper.GetChild(root, i), id) is { } child) return child;
            return null;
        }

        private Bubble? ReadBubble(FrameworkElement root)
        {
            _bubble ??= FindPart(root, "DanmakuBubbleButton") as Button;
            _dock ??= FindPart(root, "DanmakuDock");
            if (_bubble is not { IsEnabled: true, IsLoaded: true, Visibility: Visibility.Visible } button) return null;
            var box = button.TransformToVisual(root).TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
            return new(box.X, box.Y, box.Width, box.Height, AutomationProperties.GetName(button),
                _dock?.Visibility == Visibility.Visible, ReadDraft(root));
        }

        internal void ToggleBubble(string revision)
        {
            if (_captureArea?.Revision.ToString() == revision && _root != null && ReadBubble(_root) != null)
                ((IInvokeProvider)new ButtonAutomationPeer(_bubble!)).Invoke();
        }

        private bool _visible = true;
        private long _visibilityRevision;
        internal void SetVisible(bool visible)
        {
            _visible = visible;
            _visibilityRevision++;
        }

        private async Task StreamFramesAsync(WorkerHost host, FrameworkElement root)
        {
            var bitmap = new RenderTargetBitmap();
            double quality = 1;
            var cache = new WorkerFrameCache<Bubble>();
            long shown = -1;
            while (_renderWindow != null)
            {
                await Task.Delay(50);
                if (!_visible || _captureArea is not { } area || !root.IsLoaded || host.IsMinimized ||
                    root.ActualWidth <= 0 || root.ActualHeight <= 0) continue;
                try
                {
                    long visibility = _visibilityRevision;
                    if (shown != visibility)
                    {
                        cache.Reset();
                        shown = visibility;
                    }
                    double scale = Math.Min(area.Scale, MaxEdge / Math.Max(area.Width, area.Height)) * quality;
                    int targetWidth = Math.Max(1, (int)(area.Width * scale));
                    int targetHeight = Math.Max(1, (int)(area.Height * scale));
                    await bitmap.RenderAsync(root, targetWidth, targetHeight);
                    int w = bitmap.PixelWidth, h = bitmap.PixelHeight;
                    int stride = w * 4;
                    if (w == targetWidth + 1) w--;
                    if (h == targetHeight + 1) h--;
                    if (w is <= 0 or > MaxEdge || h is <= 0 or > MaxEdge) continue;
                    var pixels = await bitmap.GetPixelsAsync();
                    var bubble = ReadBubble(root);
                    var packet = await Task.Run(() =>
                    {
                        var bytes = cache.Prepare(w * h * 4);
                        using (var input = pixels.AsStream())
                        {
                            if (stride == w * 4) input.ReadExactly(bytes);
                            else for (int row = 0; row < h; row++)
                            {
                                input.Position = row * stride;
                                input.ReadExactly(bytes, row * w * 4, w * 4);
                            }
                        }
                        if (cache.Unchanged(area.Revision, w, bubble)) return Array.Empty<byte>();
                        using var data = new MemoryStream();
                        using (var encoder = new BrotliStream(data, CompressionLevel.Fastest, leaveOpen: true))
                            encoder.Write(bytes);
                        return data.Length <= MaxPacket ? data.ToArray() : null;
                    });
                    if (packet == null) { quality = Math.Max(0.125, quality * 0.75); continue; }
                    if (packet.Length != 0 && visibility == _visibilityRevision && ReferenceEquals(area, _captureArea) &&
                        await host.FrameAsync(area.Revision, w, h, packet, bubble))
                        cache.Accept(area.Revision, w, bubble);
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine($"Danmaku capture: {e.GetType().Name}");
                    await Task.Delay(500);
                }
            }
        }
    }

    private sealed partial class OverlayProxy
    {
        private long _editSequence;
        private bool _composing;

        private TextBox CreateEditor(Grid panel)
        {
            var editor = new TextBox
            {
                Visibility = Visibility.Collapsed, MinWidth = 0, MinHeight = 0,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
            };
            void SubmitDraft()
            {
                if (_composing || editor.Tag is not Draft draft || editor.IsReadOnly || !editor.IsEnabled ||
                    editor.Visibility != Visibility.Visible || !ReferenceEquals(_root?.Child, panel) ||
                    owner.Lifetime.IsCancellationRequested || (draft.Text == editor.Text && draft.Applied == _editSequence)) return;
                owner.QueueDraft(++_editSequence, editor.Text);
            }
            editor.BeforeTextChanging += (_, args) => args.Cancel = args.NewText.Length > MaxDraft;
            editor.TextCompositionStarted += (_, _) => _composing = true;
            editor.TextCompositionEnded += (_, _) => { _composing = false; SubmitDraft(); };
            editor.TextChanging += (_, _) => SubmitDraft();
            return editor;
        }

        private void UpdateEditor(TextBox editor, Draft? draft)
        {
            if (draft is not { W: > 0, H: > 0 })
            {
                editor.Visibility = Visibility.Collapsed;
                _composing = false;
                return;
            }
            editor.Margin = new Thickness(draft.X, draft.Y, 0, 0);
            editor.Width = draft.W;
            editor.Height = draft.H;
            editor.IsEnabled = draft.Enabled;
            editor.IsReadOnly = draft.ReadOnly;
            editor.PlaceholderText = draft.Placeholder;
            editor.Tag = draft;
            if (!_composing && draft.Applied == _editSequence && editor.Text != draft.Text)
                editor.Text = draft.Text;
            editor.Visibility = Visibility.Visible;
        }

        private byte[] _buffer = [];
        private Grid CreatePanel()
        {
            var panel = new Grid();
            panel.Children.Add(new Image { Stretch = Stretch.Fill, IsHitTestVisible = false });
            var toggle = new Button
            {
                Opacity = 0, Visibility = Visibility.Collapsed, MinWidth = 0, MinHeight = 0,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
            };
            toggle.Click += (_, _) =>
            {
                if (ReferenceEquals(_root?.Child, panel) && toggle.Tag is long revision &&
                    revision == owner._revision && toggle.Visibility == Visibility.Visible && !owner.Lifetime.IsCancellationRequested)
                    owner.Notify(new("danmaku.toggle", revision.ToString()));
            };
            panel.Children.Add(toggle);
            panel.Children.Add(CreateEditor(panel));
            return panel;
        }

        internal async Task<bool> PresentAsync(Call call)
        {
            if (!long.TryParse(call.A, out long revision) || revision != owner._revision ||
                !int.TryParse(call.B, out int width) || width is <= 0 or > MaxEdge ||
                !int.TryParse(call.C, out int height) || height is <= 0 or > MaxEdge ||
                call.Image is not { Length: > 0 and <= MaxPacket } packet ||
                _root?.Child is not Grid panel || panel.Children[0] is not Image { IsLoaded: true } image) return false;
            var pixels = await Task.Run(() =>
            {
                using var decoder = new BrotliStream(new MemoryStream(packet), CompressionMode.Decompress);
                int length = width * height * 4;
                var bytes = Interlocked.Exchange(ref _buffer, []);
                if (bytes.Length != length) bytes = new byte[length];
                decoder.ReadExactly(bytes);
                if (decoder.ReadByte() != -1) throw new InvalidDataException();
                return bytes;
            }, owner.Lifetime);
            if (owner.Lifetime.IsCancellationRequested || revision != owner._revision ||
                !ReferenceEquals(_root?.Child, panel)) return false;
            if (image.Source is not WriteableBitmap bitmap || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
                image.Source = bitmap = new WriteableBitmap(width, height);
            using (var buffer = bitmap.PixelBuffer.AsStream()) buffer.Write(pixels);
            Interlocked.Exchange(ref _buffer, pixels);
            bitmap.Invalidate();
#if MODULE_FAULT_TESTS
            owner.PresentedFrames++;
#endif
            var toggle = (Button)panel.Children[1];
            if (JsonSerializer.Deserialize<Bubble>(call.D!) is { W: > 0 and <= 256, H: > 0 and <= 256 } bubble)
            {
                toggle.Width = bubble.W;
                toggle.Height = bubble.H;
                toggle.Margin = new Thickness(bubble.X, bubble.Y, 0, 0);
                toggle.Tag = revision;
                toggle.Visibility = Visibility.Visible;
                AutomationProperties.SetName(toggle, bubble.Label);
                panel.Tag = bubble.Expanded;
                UpdateEditor((TextBox)panel.Children[2], bubble.Input);
            }
            else
            {
                toggle.Visibility = Visibility.Collapsed;
                UpdateEditor((TextBox)panel.Children[2], null);
            }
            return true;
        }
    }
}
