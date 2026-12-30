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
    private sealed record Bubble(double X, double Y, double W, double H, string Label, bool Expanded);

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
                _dock?.Visibility == Visibility.Visible);
        }

        internal void ToggleBubble(string revision)
        {
            if (_captureArea?.Revision.ToString() == revision && _root != null && ReadBubble(_root) != null)
                ((IInvokeProvider)new ButtonAutomationPeer(_bubble!)).Invoke();
        }

        private async Task StreamFramesAsync(WorkerHost host, FrameworkElement root)
        {
            var bitmap = new RenderTargetBitmap();
            double quality = 1;
            while (_renderWindow != null)
            {
                await Task.Delay(50);
                if (_captureArea is not { } area || !root.IsLoaded || host.IsMinimized ||
                    root.ActualWidth <= 0 || root.ActualHeight <= 0) continue;
                try
                {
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
                    var packet = await Task.Run(() =>
                    {
                        using var data = new MemoryStream();
                        using (var encoder = new BrotliStream(data, CompressionLevel.Fastest, leaveOpen: true))
                        {
                            var bytes = pixels.ToArray();
                            if (stride == w * 4) encoder.Write(bytes, 0, stride * h);
                            else for (int row = 0; row < h; row++) encoder.Write(bytes, row * stride, w * 4);
                        }
                        return data.Length <= MaxPacket ? data.ToArray() : null;
                    });
                    if (packet == null) { quality = Math.Max(0.125, quality * 0.75); continue; }
                    if (ReferenceEquals(area, _captureArea))
                        await host.FrameAsync(area.Revision, w, h, packet, ReadBubble(root));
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
                var bytes = new byte[width * height * 4];
                decoder.ReadExactly(bytes);
                if (decoder.ReadByte() != -1) throw new InvalidDataException();
                return bytes;
            }, owner.Lifetime);
            if (owner.Lifetime.IsCancellationRequested || revision != owner._revision ||
                !ReferenceEquals(_root?.Child, panel)) return false;
            if (image.Source is not WriteableBitmap bitmap || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
                image.Source = bitmap = new WriteableBitmap(width, height);
            using (var buffer = bitmap.PixelBuffer.AsStream()) buffer.Write(pixels);
            bitmap.Invalidate();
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
            }
            else toggle.Visibility = Visibility.Collapsed;
            return true;
        }
    }
}
