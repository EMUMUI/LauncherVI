using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace LauncherVI;

public sealed partial class LauncherDashboardCardsSettings : UserControl
{
    private readonly Border[] _optionCards;
    private readonly ToggleSwitch[] _optionToggles;
    private readonly TranslateTransform _contentTranslation = new();
    private readonly TranslateTransform[] _cardTranslations = [new(), new(), new()];
    private LauncherDashboardCardOptions _options;
    private Func<string, string> _text = static key => key;
    private Storyboard? _entranceStoryboard;
    private Storyboard? _statusStoryboard;
    private bool _loading;
    private bool _reduceMotion;

    public LauncherDashboardCardsSettings()
    {
        InitializeComponent();
        _optionCards = [ProgressOptionCard, TimelineOptionCard, ArchiveOptionCard];
        _optionToggles = [ProgressToggle, TimelineToggle, ArchiveToggle];
        SettingsContent.RenderTransform = _contentTranslation;
        for (var index = 0; index < _optionCards.Length; index++)
            _optionCards[index].RenderTransform = _cardTranslations[index];

        _options = LauncherDashboardCardsPreferences.Load();
        _loading = true;
        ProgressToggle.IsOn = _options.ShowProjectProgress;
        TimelineToggle.IsOn = _options.ShowNewsTimeline;
        ArchiveToggle.IsOn = _options.ShowEngineeringArchive;
        _loading = false;
    }

    public event EventHandler<LauncherDashboardCardsChangedEventArgs>? OptionsChanged;

    internal Control[] FocusStops() => _optionToggles;

    internal void ApplyLocalization(Func<string, string> text)
    {
        _text = text;
        SectionHeading.Text = text("dashboardCardsHeading");
        SectionDescription.Text = text("dashboardCardsDescription");
        ProgressOptionTitle.Text = text("dashboardProgress");
        ProgressOptionDescription.Text = text("dashboardProgressOptionDescription");
        TimelineOptionTitle.Text = text("dashboardTimeline");
        TimelineOptionDescription.Text = text("dashboardTimelineOptionDescription");
        ArchiveOptionTitle.Text = text("dashboardArchive");
        ArchiveOptionDescription.Text = text("dashboardArchiveOptionDescription");
        AutomationProperties.SetName(ProgressToggle, ProgressOptionTitle.Text);
        AutomationProperties.SetName(TimelineToggle, TimelineOptionTitle.Text);
        AutomationProperties.SetName(ArchiveToggle, ArchiveOptionTitle.Text);
    }

    internal void ApplyPalette(Brush card, Brush line, Brush title, Brush text, Brush muted, Brush accent, Brush accentSoft)
    {
        foreach (var border in _optionCards)
        {
            border.Background = card;
            border.BorderBrush = line;
        }
        SectionHeading.Foreground = title;
        ProgressOptionTitle.Foreground = text;
        TimelineOptionTitle.Foreground = text;
        ArchiveOptionTitle.Foreground = text;
        SectionDescription.Foreground = muted;
        ProgressOptionDescription.Foreground = muted;
        TimelineOptionDescription.Foreground = muted;
        ArchiveOptionDescription.Foreground = muted;
        SettingsStatus.Foreground = accent;
    }

    internal Control? FindOption(object? focused)
    {
        for (var element = focused as DependencyObject; element is not null && !ReferenceEquals(element, this);
             element = VisualTreeHelper.GetParent(element))
            if (element is Control control && _optionToggles.Contains(control))
                return control;
        return null;
    }

    internal Control? FindAdjacentOption(Control focused, int direction)
    {
        var index = Array.IndexOf(_optionToggles, focused);
        var target = index + direction;
        return index >= 0 && target >= 0 && target < _optionToggles.Length ? _optionToggles[target] : null;
    }

    internal void AnimateEntrance(bool reduceMotion)
    {
        _reduceMotion = reduceMotion;
        StopEntrance();
        if (reduceMotion)
        {
            SettingsContent.Opacity = 1;
            _contentTranslation.Y = 0;
            for (var index = 0; index < _optionCards.Length; index++)
            {
                _optionCards[index].Opacity = 1;
                _cardTranslations[index].Y = 0;
            }
            return;
        }

        SettingsContent.Opacity = 0;
        _contentTranslation.Y = 8;
        var storyboard = new Storyboard();
        AddAnimation(storyboard, SettingsContent, "Opacity", 0, 1, 0, 250, 0);
        AddAnimation(storyboard, _contentTranslation, "Y", 8, 0, 0, 320, 0);
        for (var index = 0; index < _optionCards.Length; index++)
        {
            _optionCards[index].Opacity = 0;
            _cardTranslations[index].Y = 7;
            var delay = 45 + index * 45;
            AddAnimation(storyboard, _optionCards[index], "Opacity", 0, 1, delay, 230, delay);
            AddAnimation(storyboard, _cardTranslations[index], "Y", 7, 0, delay, 280, delay);
        }
        _entranceStoryboard = storyboard;
        storyboard.Begin();
    }

    private void Option_Toggled(object sender, RoutedEventArgs args)
    {
        if (_loading)
            return;

        _options = new LauncherDashboardCardOptions(ProgressToggle.IsOn, TimelineToggle.IsOn, ArchiveToggle.IsOn);
        var saved = LauncherDashboardCardsPreferences.Save(_options);
        SettingsStatus.Text = _text(saved ? "dashboardSettingsSaved" : "dashboardSettingsSaveUnavailable");
        SettingsStatus.Visibility = Visibility.Visible;
        if (_reduceMotion)
        {
            SettingsStatus.Opacity = 1;
        }
        else
        {
            _statusStoryboard?.Stop();
            SettingsStatus.Opacity = 0;
            var storyboard = new Storyboard();
            AddAnimation(storyboard, SettingsStatus, "Opacity", 0, 1, 0, 210, 0);
            _statusStoryboard = storyboard;
            storyboard.Begin();
        }
        OptionsChanged?.Invoke(this, new LauncherDashboardCardsChangedEventArgs(_options, saved));
    }

    private static void AddAnimation(Storyboard storyboard, DependencyObject target, string property,
        double from, double to, int delayMilliseconds, int durationMilliseconds, int beginMilliseconds)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            BeginTime = TimeSpan.FromMilliseconds(beginMilliseconds),
            Duration = TimeSpan.FromMilliseconds(durationMilliseconds),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        storyboard.Children.Add(animation);
    }

    private void StopEntrance()
    {
        _entranceStoryboard?.Stop();
        _entranceStoryboard = null;
    }
}
