using System.IO;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Windows.Media.Core;
using Windows.UI;

namespace LauncherVI;

public sealed partial class LauncherThemePlayback : UserControl
{
    private const int DefaultFrameDurationMilliseconds = 160;
    private readonly LauncherThemeRenderClock _renderClock;
    private Image _front = null!;
    private Image _back = null!;
    private Storyboard? _surfaceStoryboard;
    private TaskCompletionSource? _surfaceCompletion;
    private TaskCompletionSource? _introCompletion;
    private LauncherThemePack? _theme;
    private LauncherPalette _palette;
    private Func<string, string> _text = static key => key;
    private string[] _frames = Array.Empty<string>();
    private int _loopStartIndex;
    private double _frameDurationMilliseconds;
    private TimeSpan _framePlaybackElapsed;
    private string? _displayedFrontPath;
    private string? _displayedBackPath;
    private readonly Dictionary<string, BitmapImage> _frameBitmaps = new(StringComparer.OrdinalIgnoreCase);
    private TaskCompletionSource? _webRendererCompletion;
    private bool _webRendererEventsAttached;
    private bool _webRendererAppMapped;
    private bool _webRendererThemeMapped;
    private double _statusBarScale = 1;
    private bool _loopFrames;
    private bool _stopAfterIntro;
    private bool _videoIntroActive;
    private bool _highContrast;
    private bool _reduceMotion;
    private string? _localAccentOverride;
    private LauncherThemeLoadingTextLayout _loadingTextLayout = LauncherThemeLoadingTextLayout.Vi;
    private string? _lastInformation;

    public LauncherThemePlayback()
    {
        InitializeComponent();
        _front = SceneFront;
        _back = SceneBack;
        _renderClock = new LauncherThemeRenderClock();
        _renderClock.Tick += RenderClock_Tick;
        ThemeVideoPlayer.MediaPlayer.MediaEnded += (_, _) => QueueVideoIntroCompletion();
        ThemeVideoPlayer.MediaPlayer.MediaFailed += (_, _) => QueueVideoIntroCompletion();
        ReturnButtonText.Text = _text("themeLoadingCancel");
        FallbackTitle.Text = _text("themeLoadingFallbackTitle");
        AutomationProperties.SetName(LoadingStatusBar, _text("themeLoadingFallbackTitle"));
    }

    internal event EventHandler? ReturnRequested;
    internal bool IsOpen => Visibility == Visibility.Visible;

    internal void SetPalette(LauncherPalette palette, bool highContrast, string? themeAccentOverride = null)
    {
        _palette = palette;
        _highContrast = highContrast;
        _localAccentOverride = themeAccentOverride;
        Color accent = palette.Accent;
        if (!_highContrast && _localAccentOverride is { } themeAccent && LauncherPalette.TryParseColor(themeAccent, out var parsed))
            accent = parsed;

        SetBrush("AccentBrush", _highContrast ? palette.Accent : accent);
        SetBrush("SurfaceBrush", palette.Surface);
        SetBrush("LineBrush", palette.Line);
        SetBrush("TextBrush", palette.Text);
        SetBrush("MutedBrush", palette.Muted);
        FallbackProgressRing.Foreground = new SolidColorBrush(_highContrast ? palette.Accent : accent);
        LoadingProgressBar.Foreground = new SolidColorBrush(_highContrast ? palette.Accent : accent);
        LoadingStatusBar.Background = new SolidColorBrush(_highContrast ? palette.Background : LauncherPalette.WithAlpha(palette.Surface, 244));
        LoadingStatusBar.BorderBrush = new SolidColorBrush(palette.Line);
        PlaybackRoot.Background = new SolidColorBrush(palette.Background);
        SceneScrim.Fill = new SolidColorBrush(LauncherPalette.WithAlpha(palette.Background, _highContrast ? (byte)235 : (byte)104));
        LoadingStatusText.Foreground = new SolidColorBrush(palette.Text);
    }

    internal void SetLoadingScale(int scalePercent)
    {
        _statusBarScale = Math.Clamp(scalePercent, 75, 140) / 100d;
        StatusBarScaleTransform.ScaleX = _statusBarScale;
        StatusBarScaleTransform.ScaleY = _statusBarScale;
        ApplyResponsiveSizing();
    }

    internal async Task PlayLauncherIntroAsync(LauncherThemePack theme, Func<string, string> text, bool reduceMotion)
    {
        bool useNativeSceneRenderer = theme.SupportsLayeredScenePlayback;
        if (reduceMotion || _highContrast || (!useNativeSceneRenderer && theme.LauncherIntroVideo is null && theme.LauncherIntroFrames.Count == 0))
            return;

        _text = text;
        _theme = theme;
        _reduceMotion = false;
        _loadingTextLayout = theme.LoadingTextLayout;
        FallbackPanel.Visibility = Visibility.Collapsed;
        LoadingStatusBar.Visibility = Visibility.Collapsed;
        ReturnButton.Visibility = Visibility.Collapsed;
        SceneFront.Visibility = SceneBack.Visibility = Visibility.Collapsed;
        SceneFront.Source = SceneBack.Source = null;

        if (useNativeSceneRenderer)
        {
            ClearVideo();
            _frames = Array.Empty<string>();
            _stopAfterIntro = true;
            _webRendererCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ThemeCanvasRenderer.Visibility = Visibility.Visible;
            Visibility = Visibility.Visible;
            await AnimateSurfaceAsync(opening: true, reduceMotion: false);
            try
            {
                await StartWebRendererAsync(theme, mode: "launcher");
                if (_webRendererCompletion is { } completion)
                    await completion.Task;
                await AnimateSurfaceAsync(opening: false, reduceMotion: false);
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or
                System.Runtime.InteropServices.COMException)
            {
                // A missing WebView runtime skips this optional intro without blocking launcher use.
            }
            finally
            {
                StopWebRenderer();
                ResetVisuals();
            }
            return;
        }

        _stopAfterIntro = true;
        _introCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        if (theme.LauncherIntroVideo is { } video)
        {
            _videoIntroActive = true;
            ThemeVideoPlayer.Source = MediaSource.CreateFromUri(new Uri(ResolvePath(theme, video), UriKind.Absolute));
            ThemeVideoPlayer.Visibility = Visibility.Visible;
        }
        else
        {
            _videoIntroActive = false;
            _frames = ResolveFrames(theme, theme.LauncherIntroFrames);
            _loopFrames = false;
            _loopStartIndex = _frames.Length;
            _framePlaybackElapsed = TimeSpan.Zero;
            RenderFrameBlend(0, 0, 0);
        }

        Visibility = Visibility.Visible;
        await AnimateSurfaceAsync(opening: true, reduceMotion: false);
        if (_videoIntroActive)
            ThemeVideoPlayer.MediaPlayer.Play();
        else
            StartFramePlayback(theme.FrameDurationMilliseconds > 0 ? theme.FrameDurationMilliseconds : DefaultFrameDurationMilliseconds);

        await _introCompletion.Task;
        StopFramePlayback();
        await AnimateSurfaceAsync(opening: false, reduceMotion: false);
        ResetVisuals();
    }

    internal async Task ShowGameLaunchAsync(LauncherThemePack? theme, Func<string, string> text,
        bool reduceMotion, int statusBarScalePercent)
    {
        _text = text;
        _reduceMotion = reduceMotion;
        _theme = theme;
        _loadingTextLayout = theme?.LoadingTextLayout ?? LauncherThemeLoadingTextLayout.Vi;
        FallbackTitle.Text = _text("themeLoadingFallbackTitle");
        FallbackDetail.Text = _text("themeLoadingModuleUnavailable");
        ReturnButtonText.Text = _text("themeLoadingCancel");
        SetLoadingScale(statusBarScalePercent);
        SetLoadingStatus(_text("themeLoadingModuleUnavailable"), null);
        ReturnButton.Visibility = Visibility.Visible;
        LoadingStatusBar.Visibility = Visibility.Visible;
        ClearVideo();

        if (theme?.SupportsLayeredScenePlayback == true && !_highContrast)
        {
            _frames = Array.Empty<string>();
            _stopAfterIntro = false;
            FallbackPanel.Visibility = Visibility.Collapsed;
            SceneFront.Visibility = SceneBack.Visibility = Visibility.Collapsed;
            ThemeCanvasRenderer.Visibility = Visibility.Visible;
            Visibility = Visibility.Visible;
            await AnimateSurfaceAsync(opening: true, reduceMotion: _reduceMotion);
            try
            {
                await StartWebRendererAsync(theme, mode: "game");
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or
                System.Runtime.InteropServices.COMException)
            {
                ThemeCanvasRenderer.Visibility = Visibility.Collapsed;
                FallbackPanel.Visibility = Visibility.Visible;
                FallbackProgressRing.IsActive = !_reduceMotion;
            }
            ReturnButton.Focus(FocusState.Programmatic);
            return;
        }

        var introFrames = theme is null ? Array.Empty<string>() : ResolveFrames(theme, theme.GameLaunchIntroFrames);
        var loopFrames = theme is null ? Array.Empty<string>() : ResolveFrames(theme, theme.GameLaunchLoopFrames);
        _frames = [.. introFrames, .. loopFrames];
        _loopStartIndex = introFrames.Length;
        _loopFrames = loopFrames.Length != 0;
        _stopAfterIntro = false;
        FallbackPanel.Visibility = _frames.Length == 0 || _highContrast ? Visibility.Visible : Visibility.Collapsed;
        SceneFront.Visibility = SceneBack.Visibility = Visibility.Collapsed;
        if (_frames.Length != 0 && !_highContrast)
        {
            _framePlaybackElapsed = TimeSpan.Zero;
            RenderFrameBlend(0, 0, 0);
        }

        Visibility = Visibility.Visible;
        await AnimateSurfaceAsync(opening: true, reduceMotion: _reduceMotion);
        if (_frames.Length > 1 && !_reduceMotion && !_highContrast)
            StartFramePlayback(theme?.FrameDurationMilliseconds is > 0 and <= 10_000
                ? theme.FrameDurationMilliseconds : DefaultFrameDurationMilliseconds);
        FallbackProgressRing.IsActive = !_reduceMotion && FallbackPanel.Visibility == Visibility.Visible;
        ReturnButton.Focus(FocusState.Programmatic);
    }

    internal void SetLoadingStatus(string? information, double? percentage)
    {
        LoadingStatusText.Text = FormatLoadingStatus(_loadingTextLayout, information, percentage, _text);
        LoadingProgressBar.IsIndeterminate = percentage is null && !_reduceMotion;
        LoadingProgressBar.Visibility = percentage is null && _reduceMotion ? Visibility.Collapsed : Visibility.Visible;
        if (percentage is { } actual)
            LoadingProgressBar.Value = actual;

        string info = string.IsNullOrWhiteSpace(information) ? _text("themeLoadingProgressUnknown") : information.Trim();
        if (!_reduceMotion && !string.Equals(_lastInformation, info, StringComparison.Ordinal) && LoadingStatusBar.Visibility == Visibility.Visible)
            AnimateStatusText();
        _lastInformation = info;
    }

    internal static string FormatLoadingStatus(LauncherThemeLoadingTextLayout layout, string? information,
        double? percentage, Func<string, string> text)
    {
        if (percentage is { } progress && (!double.IsFinite(progress) || progress is < 0 or > 100))
            throw new ArgumentOutOfRangeException(nameof(percentage), "Loading progress must be between 0 and 100.");
        string info = string.IsNullOrWhiteSpace(information) ? text("themeLoadingProgressUnknown") : information.Trim();
        string percent = percentage is { } value
            ? $"{Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), 0, 100)}%"
            : string.Empty;
        return layout switch
        {
            LauncherThemeLoadingTextLayout.Iv => string.IsNullOrEmpty(percent)
                ? $"{text("themeLoadingEntering")} - {info}"
                : $"{percent} {text("themeLoadingEntering")} - {info}",
            LauncherThemeLoadingTextLayout.V => string.IsNullOrEmpty(percent)
                ? $"{info}…"
                : $"{info} {percent}...",
            _ => string.IsNullOrEmpty(percent) ? info : $"{percent} {info}"
        };
    }

    internal async Task HideAsync()
    {
        StopFramePlayback();
        StopWebRenderer();
        ClearVideo();
        await AnimateSurfaceAsync(opening: false, reduceMotion: _reduceMotion);
        ResetVisuals();
    }

    internal void DisposePlayback()
    {
        StopFramePlayback();
        StopSurfaceAnimation();
        StopWebRenderer();
        ClearVideo();
        _introCompletion?.TrySetResult();
        _introCompletion = null;
        ResetVisuals();
    }

    private async Task StartWebRendererAsync(LauncherThemePack theme, string mode)
    {
        await ThemeCanvasRenderer.EnsureCoreWebView2Async();
        CoreWebView2 core = ThemeCanvasRenderer.CoreWebView2;
        if (!_webRendererEventsAttached)
        {
            core.NavigationStarting += ThemeRenderer_NavigationStarting;
            core.WebMessageReceived += ThemeRenderer_WebMessageReceived;
            core.Settings.IsScriptEnabled = true;
            core.Settings.IsWebMessageEnabled = true;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            _webRendererEventsAttached = true;
        }

        if (!_webRendererAppMapped)
        {
            string rendererRoot = Path.Combine(AppContext.BaseDirectory, "assets", "theme-player");
            if (!Directory.Exists(rendererRoot))
                throw new DirectoryNotFoundException("The built-in theme renderer assets are missing.");
            core.SetVirtualHostNameToFolderMapping(
                "launcher-theme.local", rendererRoot, CoreWebView2HostResourceAccessKind.DenyCors);
            _webRendererAppMapped = true;
        }

        if (_webRendererThemeMapped)
            core.ClearVirtualHostNameToFolderMapping("theme-assets.local");
        core.SetVirtualHostNameToFolderMapping(
            "theme-assets.local", theme.RootPath, CoreWebView2HostResourceAccessKind.Allow);
        _webRendererThemeMapped = true;
        _webRendererCompletion = mode == "launcher"
            ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
            : null;
        ThemeCanvasRenderer.Visibility = Visibility.Visible;

        string query = $"?themeBase={Uri.EscapeDataString("https://theme-assets.local/")}" +
            $"&mode={Uri.EscapeDataString(mode)}&variant={Uri.EscapeDataString(theme.GameVariant)}&run={Guid.NewGuid():N}";
        ThemeCanvasRenderer.Source = new Uri($"https://launcher-theme.local/index.html{query}", UriKind.Absolute);
    }

    private void ThemeRenderer_NavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) && uri.Scheme == "about" && uri.AbsoluteUri == "about:blank")
            return;
        args.Cancel = !Uri.TryCreate(args.Uri, UriKind.Absolute, out uri) ||
            !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "launcher-theme.local", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.AbsolutePath, "/index.html", StringComparison.OrdinalIgnoreCase);
    }

    private void ThemeRenderer_WebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var message = JsonDocument.Parse(args.WebMessageAsJson);
            string? type = message.RootElement.TryGetProperty("type", out var typeElement)
                ? typeElement.GetString() : null;
            if (type == "completed")
            {
                _webRendererCompletion?.TrySetResult();
            }
            else if (type == "error")
            {
                _webRendererCompletion?.TrySetResult();
                ThemeCanvasRenderer.Visibility = Visibility.Collapsed;
                FallbackPanel.Visibility = Visibility.Visible;
                FallbackDetail.Text = _text("themeLoadingModuleUnavailable");
                FallbackProgressRing.IsActive = !_reduceMotion;
            }
        }
        catch (JsonException)
        {
            // Ignore messages that are not valid JSON from the trusted renderer page.
        }
    }

    private void StopWebRenderer()
    {
        _webRendererCompletion?.TrySetResult();
        _webRendererCompletion = null;
        if (ThemeCanvasRenderer.CoreWebView2 is { } core)
        {
            if (ThemeCanvasRenderer.Visibility == Visibility.Visible)
                _ = ThemeCanvasRenderer.ExecuteScriptAsync("window.stopThemePlayback?.();");
            if (_webRendererThemeMapped)
            {
                core.ClearVirtualHostNameToFolderMapping("theme-assets.local");
                _webRendererThemeMapped = false;
            }
            ThemeCanvasRenderer.Source = new Uri("about:blank");
        }
        ThemeCanvasRenderer.Visibility = Visibility.Collapsed;
    }

    private void ApplyTheme(LauncherThemePack theme)
    {
        _theme = theme;
        _loadingTextLayout = theme.LoadingTextLayout;
        SetPalette(_palette, _highContrast, _localAccentOverride);
    }

    private static string[] ResolveFrames(LauncherThemePack theme, IReadOnlyList<string> frames) =>
        frames.Select(frame => ResolvePath(theme, frame)).ToArray();

    private static string ResolvePath(LauncherThemePack theme, string relativePath) =>
        Path.GetFullPath(Path.Combine(theme.RootPath, relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private void StartFramePlayback(int intervalMilliseconds)
    {
        StopFramePlayback();
        _frameDurationMilliseconds = Math.Clamp(intervalMilliseconds, 16, 10_000);
        _framePlaybackElapsed = TimeSpan.Zero;
        _renderClock.Start();
    }

    private void StopFramePlayback()
    {
        _renderClock.Stop();
        _framePlaybackElapsed = TimeSpan.Zero;
    }

    private void RenderClock_Tick(object? sender, LauncherThemeRenderTickEventArgs args)
    {
        if (_frames.Length == 0 || _frameDurationMilliseconds <= 0)
            return;

        // Advance from the bounded render delta. The display refresh rate only
        // controls how often this is sampled; it never changes playback speed.
        _framePlaybackElapsed += args.Delta;
        double elapsedMilliseconds = _framePlaybackElapsed.TotalMilliseconds;
        double framePosition = elapsedMilliseconds / _frameDurationMilliseconds;

        if (_stopAfterIntro)
        {
            if (framePosition >= _frames.Length)
            {
                RenderFrameBlend(_frames.Length - 1, _frames.Length - 1, 0);
                StopFramePlayback();
                _introCompletion?.TrySetResult();
                return;
            }

            RenderFiniteFramePosition(framePosition);
            return;
        }

        if (_loopFrames && _loopStartIndex < _frames.Length)
        {
            double introDuration = _loopStartIndex;
            if (framePosition < introDuration)
            {
                RenderFiniteFramePosition(framePosition);
                return;
            }

            double loopPosition = framePosition - introDuration;
            int loopCount = _frames.Length - _loopStartIndex;
            int loopOffset = (int)Math.Floor(loopPosition) % loopCount;
            double fraction = loopPosition - Math.Floor(loopPosition);
            int index = _loopStartIndex + loopOffset;
            int next = _loopStartIndex + ((loopOffset + 1) % loopCount);
            RenderFrameBlend(index, next, FadeFraction(fraction));
            return;
        }

        RenderFiniteFramePosition(framePosition);
    }

    private void RenderFiniteFramePosition(double framePosition)
    {
        if (_frames.Length == 0)
            return;

        double clampedPosition = Math.Clamp(framePosition, 0, _frames.Length - 1);
        int index = Math.Min((int)Math.Floor(clampedPosition), _frames.Length - 1);
        double fraction = clampedPosition - index;
        int next = Math.Min(index + 1, _frames.Length - 1);
        RenderFrameBlend(index, next, next == index ? 0 : FadeFraction(fraction));
    }

    private static double FadeFraction(double frameFraction) =>
        Math.Clamp(frameFraction * 2, 0, 1);

    private void RenderFrameBlend(int index, int nextIndex, double blend)
    {
        if (_frames.Length == 0)
            return;
        index = Math.Clamp(index, 0, _frames.Length - 1);
        nextIndex = Math.Clamp(nextIndex, 0, _frames.Length - 1);
        blend = Math.Clamp(blend, 0, 1);

        string frontPath = _frames[index];
        string backPath = _frames[nextIndex];
        if (!File.Exists(frontPath) || !File.Exists(backPath))
        {
            if (_stopAfterIntro)
                _introCompletion?.TrySetResult();
            return;
        }

        if (!string.Equals(_displayedFrontPath, frontPath, StringComparison.OrdinalIgnoreCase))
        {
            _front.Source = GetFrameBitmap(frontPath);
            _displayedFrontPath = frontPath;
        }
        _front.Visibility = Visibility.Visible;
        _front.Opacity = backPath.Equals(frontPath, StringComparison.OrdinalIgnoreCase) ? 1 : 1 - blend;

        if (backPath.Equals(frontPath, StringComparison.OrdinalIgnoreCase) || blend <= 0)
        {
            _back.Visibility = Visibility.Collapsed;
            _back.Opacity = 0;
            return;
        }

        if (!string.Equals(_displayedBackPath, backPath, StringComparison.OrdinalIgnoreCase))
        {
            _back.Source = GetFrameBitmap(backPath);
            _displayedBackPath = backPath;
        }
        _back.Visibility = Visibility.Visible;
        _back.Opacity = blend;
    }

    private BitmapImage GetFrameBitmap(string path)
    {
        if (_frameBitmaps.TryGetValue(path, out var bitmap))
            return bitmap;

        bitmap = new BitmapImage(new Uri(path, UriKind.Absolute));
        _frameBitmaps[path] = bitmap;
        return bitmap;
    }

    private Task AnimateSurfaceAsync(bool opening, bool reduceMotion)
    {
        StopSurfaceAnimation();
        if (reduceMotion)
        {
            PlaybackRoot.Opacity = opening ? 1 : 0;
            PlaybackTranslation.Y = 0;
            if (!opening)
                Visibility = Visibility.Collapsed;
            return Task.CompletedTask;
        }

        if (opening)
        {
            Visibility = Visibility.Visible;
            PlaybackRoot.Opacity = 0;
            PlaybackTranslation.Y = 18;
        }

        var storyboard = new Storyboard();
        var fade = new DoubleAnimation
        {
            From = PlaybackRoot.Opacity,
            To = opening ? 1 : 0,
            Duration = TimeSpan.FromMilliseconds(opening ? 300 : 240),
            EasingFunction = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseIn },
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(fade, PlaybackRoot);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var move = new DoubleAnimation
        {
            From = PlaybackTranslation.Y,
            To = opening ? 0 : 12,
            Duration = TimeSpan.FromMilliseconds(opening ? 360 : 260),
            EasingFunction = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseIn },
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(move, PlaybackTranslation);
        Storyboard.SetTargetProperty(move, "Y");
        storyboard.Children.Add(fade);
        storyboard.Children.Add(move);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _surfaceCompletion = completion;
        storyboard.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_surfaceStoryboard, storyboard))
                return;
            _surfaceStoryboard = null;
            _surfaceCompletion = null;
            if (!opening)
                Visibility = Visibility.Collapsed;
            storyboard.Stop();
            completion.TrySetResult();
        };
        _surfaceStoryboard = storyboard;
        storyboard.Begin();
        return completion.Task;
    }

    private void StopSurfaceAnimation()
    {
        _surfaceCompletion?.TrySetResult();
        _surfaceCompletion = null;
        _surfaceStoryboard?.Stop();
        _surfaceStoryboard = null;
    }

    private void AnimateStatusText()
    {
        var animation = new DoubleAnimation
        {
            From = 0.65,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(animation, LoadingStatusText);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Begin();
    }

    private void SetBrush(string key, Color color)
    {
        if (Resources[key] is SolidColorBrush brush)
            brush.Color = color;
    }

    private void QueueVideoIntroCompletion()
    {
        if (!_videoIntroActive)
            return;
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (!_videoIntroActive)
                return;
            _videoIntroActive = false;
            _introCompletion?.TrySetResult();
        });
    }

    private void ClearVideo()
    {
        _videoIntroActive = false;
        ThemeVideoPlayer.MediaPlayer.Pause();
        ThemeVideoPlayer.Source = null;
        ThemeVideoPlayer.Visibility = Visibility.Collapsed;
    }

    private void ResetVisuals()
    {
        _frames = Array.Empty<string>();
        _loopStartIndex = 0;
        _frameDurationMilliseconds = 0;
        _framePlaybackElapsed = TimeSpan.Zero;
        _displayedFrontPath = null;
        _displayedBackPath = null;
        _frameBitmaps.Clear();
        _loopFrames = false;
        _stopAfterIntro = false;
        _videoIntroActive = false;
        _lastInformation = null;
        StopWebRenderer();
        ClearVideo();
        _front.Source = null;
        _back.Source = null;
        _front.Visibility = Visibility.Collapsed;
        _back.Visibility = Visibility.Collapsed;
        _front.Opacity = 1;
        _back.Opacity = 0;
        SceneScrim.Visibility = Visibility.Visible;
        FallbackPanel.Visibility = Visibility.Visible;
        LoadingStatusBar.Visibility = Visibility.Visible;
        ReturnButton.Visibility = Visibility.Visible;
        PlaybackRoot.Opacity = 0;
        PlaybackTranslation.Y = 18;
        Visibility = Visibility.Collapsed;
    }

    private void PlaybackRoot_SizeChanged(object sender, SizeChangedEventArgs args) => ApplyResponsiveSizing();

    private void ApplyResponsiveSizing()
    {
        double width = PlaybackRoot.ActualWidth;
        if (width <= 0)
            return;
        double margin = width < 520 ? 14 : 28;
        double available = Math.Max(120, width - margin * 2);
        LoadingStatusBar.Margin = new Thickness(margin);
        LoadingStatusBar.Width = Math.Min(420, available / _statusBarScale);
        ReturnButton.Margin = new Thickness(margin);
    }

    private void ReturnButton_Click(object sender, RoutedEventArgs args) => ReturnRequested?.Invoke(this, EventArgs.Empty);
}
