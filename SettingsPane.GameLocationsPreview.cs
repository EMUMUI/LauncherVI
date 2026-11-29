using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace LauncherVI;

public sealed partial class SettingsPane
{
    private Storyboard? _gameLocationsStoryboard;
    private Storyboard? _gameLocationsStatusStoryboard;
    private bool _demoGameSelected;
    private bool _demoRepositorySelected;
    private bool _demoShaderCustom;
    private int _demoCacheSizeMb;
    private string? _gameLocationsStatusKey;

    private void ApplyGameLocationsLocalization()
    {
        GameLocationsHeading.Text = _text("gameLocationsHeading");
        GameLocationsNotice.Text = _text("gameLocationsPreviewNotice");
        PreviewGamePathLabel.Text = _text("gameExecutableLabel");
        PreviewGamePathHint.Text = _text("gameExecutableHint");
        PreviewRepositoryPathLabel.Text = _text("repositoryDirectoryLabel");
        PreviewShaderPathLabel.Text = _text("shaderCachePathLabel");
        PreviewShaderSizeLabel.Text = _text("shaderCacheSizeLabel");
        PreviewShaderClearButton.Content = _text("shaderCacheClear");
        UpdateGameLocationsPreview();
        if (_gameLocationsStatusKey is { } status)
            PreviewLocationsStatus.Text = _text(status);
    }

    private void UpdateGameLocationsPreview()
    {
        string Example(string value) => string.Format(_text("gameLocationsExampleValueFormat"), value);
        string ExampleAction(bool active) => _text(active ? "gameLocationsResetExample" : "gameLocationsChooseExample");
        PreviewGamePathValue.Text = _demoGameSelected ? Example("PreviewGame.exe") : _text("gameExecutableUnset");
        PreviewGamePathButton.Content = ExampleAction(_demoGameSelected);
        PreviewRepositoryPathValue.Text = _demoRepositorySelected ? Example("Repositories") : _text("repositoryDirectoryUnset");
        PreviewRepositoryPathButton.Content = ExampleAction(_demoRepositorySelected);
        PreviewShaderPathButton.IsEnabled = PreviewShaderClearButton.IsEnabled = _demoGameSelected;
        PreviewShaderPathButton.Content = ExampleAction(_demoShaderCustom);
        PreviewShaderPathValue.Text = !_demoGameSelected ? _text("shaderCacheDefaultPath")
            : _demoShaderCustom ? Example("ShaderCache")
            : string.Format(_text("shaderCacheAutomaticFormat"), ".shadercache");
        PreviewShaderSizeValue.Text = _demoGameSelected ? $"{_demoCacheSizeMb} MB" : _text("shaderCacheSizeUnknown");
        AutomationProperties.SetName(PreviewGamePathButton, $"{PreviewGamePathLabel.Text} · {PreviewGamePathButton.Content}");
        AutomationProperties.SetName(PreviewRepositoryPathButton, $"{PreviewRepositoryPathLabel.Text} · {PreviewRepositoryPathButton.Content}");
        AutomationProperties.SetName(PreviewShaderPathButton, $"{PreviewShaderPathLabel.Text} · {PreviewShaderPathButton.Content}");
    }

    private void AnimateGameLocations()
    {
        _gameLocationsStoryboard?.Stop();
        _gameLocationsStoryboard = null;
        if (_reduceMotion)
        {
            GameLocationsPreview.Opacity = 1;
            GameLocationsTranslation.Y = 0;
            return;
        }

        GameLocationsPreview.Opacity = 0;
        GameLocationsTranslation.Y = 8;
        var storyboard = CreateContentEntrance(GameLocationsPreview, GameLocationsTranslation, 230, 290);
        storyboard.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_gameLocationsStoryboard, storyboard))
                return;
            GameLocationsPreview.Opacity = 1;
            GameLocationsTranslation.Y = 0;
            storyboard.Stop();
            _gameLocationsStoryboard = null;
        };
        _gameLocationsStoryboard = storyboard;
        storyboard.Begin();
    }

    private void ShowGameLocationsPreviewStatus(string key)
    {
        _gameLocationsStatusKey = key;
        PreviewLocationsStatus.Text = _text(key);
        _gameLocationsStatusStoryboard?.Stop();
        _gameLocationsStatusStoryboard = null;
        PreviewLocationsStatus.Visibility = Visibility.Visible;
        if (_reduceMotion || !_isOpen)
        {
            PreviewLocationsStatus.Opacity = 1;
            return;
        }

        PreviewLocationsStatus.Opacity = 0;
        var animation = new DoubleAnimation
        {
            To = 1,
            Duration = TimeSpan.FromMilliseconds(190),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(animation, PreviewLocationsStatus);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_gameLocationsStatusStoryboard, storyboard))
                return;
            PreviewLocationsStatus.Opacity = 1;
            storyboard.Stop();
            _gameLocationsStatusStoryboard = null;
        };
        _gameLocationsStatusStoryboard = storyboard;
        storyboard.Begin();
    }

    private void PreviewGamePathButton_Click(object sender, RoutedEventArgs args)
    {
        _demoGameSelected = !_demoGameSelected;
        _demoShaderCustom = false;
        _demoCacheSizeMb = _demoGameSelected ? 64 : 0;
        UpdateGameLocationsPreview();
        HideGameLocationsStatus();
    }

    private void PreviewRepositoryPathButton_Click(object sender, RoutedEventArgs args)
    {
        _demoRepositorySelected = !_demoRepositorySelected;
        UpdateGameLocationsPreview();
        HideGameLocationsStatus();
    }

    private void PreviewShaderPathButton_Click(object sender, RoutedEventArgs args)
    {
        if (!_demoGameSelected)
            return;
        _demoShaderCustom = !_demoShaderCustom;
        UpdateGameLocationsPreview();
        HideGameLocationsStatus();
    }

    private void PreviewShaderClearButton_Click(object sender, RoutedEventArgs args)
    {
        if (!_demoGameSelected)
            return;
        _demoCacheSizeMb = 0;
        UpdateGameLocationsPreview();
        ShowGameLocationsPreviewStatus("shaderPreviewCleared");
    }

    private void HideGameLocationsStatus()
    {
        _gameLocationsStatusKey = null;
        _gameLocationsStatusStoryboard?.Stop();
        _gameLocationsStatusStoryboard = null;
        PreviewLocationsStatus.Visibility = Visibility.Collapsed;
    }

    private Control[] GeneralSettingsFocusStops()
    {
        Control[] controls = [PreviewGamePathButton, PreviewRepositoryPathButton,
            PreviewShaderPathButton, PreviewShaderClearButton, .. DashboardCardsSettingsControl.FocusStops()];
        return controls.Where(control => control.IsEnabled).ToArray();
    }

    private Control? FindGeneralHorizontalStop(Control focused, int direction) =>
        ReferenceEquals(focused, PreviewShaderPathButton) && direction > 0 ? PreviewShaderClearButton
        : ReferenceEquals(focused, PreviewShaderClearButton) && direction < 0 ? PreviewShaderPathButton : null;

    private static Control? FindSettingsFocusStop(object? focused, IEnumerable<Control> stops)
    {
        var controls = stops as IReadOnlyCollection<Control> ?? stops.ToArray();
        for (var element = focused as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element is Control control && controls.Contains(control))
                return control;
        return null;
    }
}
