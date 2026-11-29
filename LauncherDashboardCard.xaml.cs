using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace LauncherVI;

public sealed partial class LauncherDashboardCard : UserControl
{
    private readonly TranslateTransform _translation = new();
    private Storyboard? _activeStoryboard;
    private string? _title;
    private string? _primary;
    private string? _detail;
    private string? _badge;
    private string? _glyph;
    private bool _compactPrimary;

    public LauncherDashboardCard()
    {
        InitializeComponent();
        RenderTransform = _translation;
    }

    internal void ApplyPalette(Brush surface, Brush line, Brush text, Brush muted, Brush accent, Brush accentSoft)
    {
        CardSurface.Background = surface;
        CardSurface.BorderBrush = line;
        CardPrimary.Foreground = text;
        CardTitle.Foreground = muted;
        CardDetail.Foreground = muted;
        CardIcon.Foreground = accent;
        StaleBadge.Background = accentSoft;
        StaleBadgeText.Foreground = accent;
    }

    internal bool SetContent(string title, string primary, string detail, string glyph, string? staleBadge,
        bool compactPrimary)
    {
        if (_title == title && _primary == primary && _detail == detail && _glyph == glyph &&
            _badge == staleBadge && _compactPrimary == compactPrimary)
            return false;

        StopAnimation();
        _title = title;
        _primary = primary;
        _detail = detail;
        _glyph = glyph;
        _badge = staleBadge;
        _compactPrimary = compactPrimary;
        CardTitle.Text = title;
        CardPrimary.Text = primary;
        CardPrimary.Visibility = string.IsNullOrWhiteSpace(primary) ? Visibility.Collapsed : Visibility.Visible;
        CardPrimary.FontSize = compactPrimary ? 14 : 20;
        CardDetail.Text = detail;
        CardDetail.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        CardIcon.Glyph = glyph;
        StaleBadgeText.Text = staleBadge ?? string.Empty;
        StaleBadge.Visibility = string.IsNullOrWhiteSpace(staleBadge) ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(this, string.Join(". ", new[] { title, primary, detail }
            .Where(value => !string.IsNullOrWhiteSpace(value))));
        return true;
    }

    internal void AnimateIn(bool reduceMotion, int delayMilliseconds)
    {
        if (reduceMotion)
        {
            Opacity = 1;
            _translation.Y = 0;
            return;
        }
        StartAnimation(0, 1, 8, 0, TimeSpan.FromMilliseconds(330), TimeSpan.FromMilliseconds(390),
            TimeSpan.FromMilliseconds(delayMilliseconds));
    }

    internal void AnimateChange(bool reduceMotion)
    {
        if (reduceMotion)
        {
            Opacity = 1;
            _translation.Y = 0;
            return;
        }
        StartAnimation(0.76, 1, 3, 0, TimeSpan.FromMilliseconds(190), TimeSpan.FromMilliseconds(240), TimeSpan.Zero);
    }

    internal void AnimateOut(bool reduceMotion, Action completed)
    {
        StopAnimation();
        if (reduceMotion)
        {
            Opacity = 0;
            completed();
            return;
        }

        var storyboard = BuildAnimation(Opacity, 0, _translation.Y, -5,
            TimeSpan.FromMilliseconds(160), TimeSpan.FromMilliseconds(190), TimeSpan.Zero);
        storyboard.Completed += (_, _) => completed();
        _activeStoryboard = storyboard;
        storyboard.Begin();
    }

    private void StartAnimation(double fromOpacity, double toOpacity, double fromY, double toY,
        TimeSpan fadeDuration, TimeSpan moveDuration, TimeSpan delay)
    {
        StopAnimation();
        Opacity = fromOpacity;
        _translation.Y = fromY;
        _activeStoryboard = BuildAnimation(fromOpacity, toOpacity, fromY, toY, fadeDuration, moveDuration, delay);
        _activeStoryboard.Begin();
    }

    private Storyboard BuildAnimation(double fromOpacity, double toOpacity, double fromY, double toY,
        TimeSpan fadeDuration, TimeSpan moveDuration, TimeSpan delay)
    {
        var storyboard = new Storyboard();
        var fade = new DoubleAnimation
        {
            From = fromOpacity,
            To = toOpacity,
            BeginTime = delay,
            Duration = fadeDuration,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fade, this);
        Storyboard.SetTargetProperty(fade, "Opacity");
        storyboard.Children.Add(fade);

        var movement = new DoubleAnimation
        {
            From = fromY,
            To = toY,
            BeginTime = delay,
            Duration = moveDuration,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(movement, _translation);
        Storyboard.SetTargetProperty(movement, "Y");
        storyboard.Children.Add(movement);
        return storyboard;
    }

    private void StopAnimation()
    {
        _activeStoryboard?.Stop();
        _activeStoryboard = null;
    }
}
