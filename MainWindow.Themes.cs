using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Windows.Storage.Pickers;
using VirtualKey = Windows.System.VirtualKey;

namespace LauncherVI;

public sealed partial class MainWindow
{
    private LauncherThemePackStore? _themePackStore;
    private IReadOnlyList<LauncherThemePack> _installedThemePacks = Array.Empty<LauncherThemePack>();
    private LauncherThemePack? _activeThemePack;
    private readonly LauncherThemeSoundPlayer _themeSoundPlayer = new();
    private Storyboard? _shellStoryboard;
    private TaskCompletionSource? _shellTransitionCompletion;
    private CancellationTokenSource? _themePreviewCancellation;
    private bool _launchLoadingScreenOpen;
    private bool _inlineLaunchLoading;
    private bool _hasProtocolActivation;
    private bool _themeStoreUnavailable;
    private bool _suppressNextRepositoryPickerOpenSound;
    private readonly HashSet<Control> _themePointerTargets = new();
    private readonly ConditionalWeakTable<UIElement, object> _themeSoundKeyScopes = new();
    private PointerEventHandler? _themeSliderReleaseHandler;
    private object? _pendingThemeKeySound;

    private void InitializeThemeSystem()
    {
        try
        {
            var store = new LauncherThemePackStore();
            _themePackStore = store;
            try
            {
                _installedThemePacks = store.LoadInstalled();
            }
            catch (Exception error) when (IsThemeStoreError(error))
            {
                _themeStoreUnavailable = true;
                _installedThemePacks = Array.Empty<LauncherThemePack>();
            }
        }
        catch (Exception error) when (IsThemeStoreError(error))
        {
            _themeStoreUnavailable = true;
            _themePackStore = null;
            _installedThemePacks = Array.Empty<LauncherThemePack>();
        }

        _activeThemePack = _installedThemePacks.FirstOrDefault(theme => theme.Id == _appearance.ActiveThemePackId);
        PreferencesPane.SetThemePacks(_installedThemePacks);
        if (_themeStoreUnavailable)
            PreferencesPane.SetThemePackStatus(_text.Get("themePackInvalidInstalled"), error: true);
        PreferencesPane.ThemePackInstallRequested += ThemePackInstallRequested;
        PreferencesPane.ThemePreviewRequested += ThemePreviewRequested;
        PreferencesPane.ThemePackUninstallRequested += ThemePackUninstallRequested;
        ThemePlayback.ReturnRequested += (_, _) =>
        {
            PlayThemeSound("back");
            _ = ReturnFromLaunchLoadingAsync();
        };
        Root.KeyDown += Root_KeyDown;
        InitializeThemeSounds();
        ThemePlayback.SetPalette(_palette, _highContrast,
            _appearance.UseThemeColorOverride ? _activeThemePack?.DanmakuAccent : null);
        ThemePlayback.SetLoadingScale(_appearance.LoadingStatusBarScalePercent);
        ApplyAppearance();
    }

    private static bool IsThemeStoreError(Exception error) => error is LauncherThemePackStoreException or IOException or
        UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;
    private async void ThemePackInstallRequested(object? sender, EventArgs args)
    {
        if (_closed)
            return;
        if (_themePackStore is not { } store)
        {
            PreferencesPane.SetThemePackStatus(_text.Get("themePackInvalidInstalled"), error: true);
            return;
        }

        try
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".vitheme");
            picker.CommitButtonText = _text.Get("themePackInstall");
            var selectedFile = await picker.PickSingleFileAsync();
            if (selectedFile is null || _closed)
                return;

            LauncherThemePack installed = await store.InstallArchiveAsync(selectedFile.Path, _lifetime.Token);
            if (_closed)
                return;

            RefreshInstalledThemePacks();
            PreferencesPane.SetThemePackStatus(string.Format(_text.Get("themePackInstalledFormat"), installed.DisplayName));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (LauncherThemePackAlreadyInstalledException)
        {
            if (!_closed)
                PreferencesPane.SetThemePackStatus(_text.Get("themePackInstallConflict"), error: true);
        }
        catch (Exception error) when (IsThemeStoreError(error) || error is InvalidDataException or InvalidOperationException or
            System.Runtime.InteropServices.COMException)
        {
            if (!_closed)
                PreferencesPane.SetThemePackStatus(_text.Get("themePackInstallFailed"), error: true);
        }
    }
    private async void ThemePreviewRequested(LauncherThemePreviewKind kind)
    {
        if (_closed || _activeThemePack is null)
            return;

        if (PreferencesPane.IsOpen)
            await PreferencesPane.DismissForThemePreviewAsync();
        if (_closed || _activeThemePack is null)
            return;

        if (kind == LauncherThemePreviewKind.LauncherIntro)
        {
            if (_activeThemePack.LauncherIntroFrames.Count == 0 && _activeThemePack.LauncherIntroVideo is null && !_activeThemePack.SupportsLayeredScenePlayback)
                return;
            SetMainInteractive(false);
            try
            {
                await ThemePlayback.PlayLauncherIntroAsync(_activeThemePack, _text.Get, _reduceMotion);
            }
            finally
            {
                if (!_closed && !_launchLoadingScreenOpen)
                {
                    SetMainInteractive(true);
                    LaunchButton.Focus(FocusState.Programmatic);
                }
            }
            return;
        }

        await ShowGameLoadingPreviewAsync();
    }

    internal void SetGameLaunchLoadingStatus(string? information, double? percentage = null)
    {
        var layout = _activeThemePack?.LoadingTextLayout ?? LauncherThemeLoadingTextLayout.Vi;
        if (_launchLoadingScreenOpen)
        {
            ThemePlayback.SetLoadingStatus(information, percentage);
            return;
        }
        if (_inlineLaunchLoading)
        {
            LaunchHint.Text = LauncherThemePlayback.FormatLoadingStatus(layout, information, percentage, _text.Get);
            LaunchProgressBar.IsIndeterminate = percentage is null;
            if (percentage is { } value)
                LaunchProgressBar.Value = Math.Clamp(value, 0, 100);
        }
    }

    private async Task BeginGameLaunchLoadingAsync()
    {
        if (_launchLoadingScreenOpen || _inlineLaunchLoading || _closed)
            return;

        if (_activeThemePack is null || !_appearance.UseGameLoadingScreen)
        {
            BeginInlineLaunchLoading();
            return;
        }

        _launchLoadingScreenOpen = true;
        LaunchButton.IsEnabled = false;
        SetMainInteractive(false);
        await AnimateLauncherShellAsync(show: false);
        if (_closed)
            return;
        await ThemePlayback.ShowGameLaunchAsync(_activeThemePack, _text.Get, _reduceMotion,
            _appearance.LoadingStatusBarScalePercent);
    }

    private void BeginInlineLaunchLoading()
    {
        _inlineLaunchLoading = true;
        LaunchButton.IsEnabled = false;
        LaunchLabel.Text = _text.Get("themeLoadingInlineLabel");
        LaunchHint.Text = _text.Get("themeLoadingInlineHint");
        LaunchProgressBar.Value = 0;
        LaunchProgressBar.IsIndeterminate = true;
        LaunchProgressBar.Visibility = Visibility.Visible;
    }

    private void CancelInlineLaunchLoading()
    {
        if (!_inlineLaunchLoading)
            return;
        _inlineLaunchLoading = false;
        LaunchButton.IsEnabled = true;
        LaunchProgressBar.IsIndeterminate = false;
        LaunchProgressBar.Value = 0;
        LaunchProgressBar.Visibility = Visibility.Collapsed;
        LaunchLabel.Text = _text.Get("launch");
        UpdateLaunchHint();
        LaunchButton.Focus(FocusState.Programmatic);
    }

    private async Task ShowGameLoadingPreviewAsync()
    {
        if (_closed || _launchLoadingScreenOpen || _inlineLaunchLoading)
            return;

        _launchLoadingScreenOpen = true;
        LaunchButton.IsEnabled = false;
        _themePreviewCancellation?.Cancel();
        _themePreviewCancellation?.Dispose();
        _themePreviewCancellation = new CancellationTokenSource();
        CancellationToken cancellation = _themePreviewCancellation.Token;
        SetMainInteractive(false);
        await AnimateLauncherShellAsync(show: false);
        if (_closed || cancellation.IsCancellationRequested)
            return;

        await ThemePlayback.ShowGameLaunchAsync(_activeThemePack, _text.Get, _reduceMotion,
            _appearance.LoadingStatusBarScalePercent);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(12), cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        if (!cancellation.IsCancellationRequested && !_closed)
            await ReturnFromLaunchLoadingAsync();
    }

    private async void ThemePackUninstallRequested(string id) => await UninstallThemePackAsync(id);

    private async Task UninstallThemePackAsync(string id)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme,
            CornerRadius = new CornerRadius(_appearance.WindowStyle == AppearanceWindowStyle.Windows11 ? 8 : 0),
            Title = _text.Get("themePackConfirmRemoveTitle"),
            Content = _text.Get("themePackConfirmRemoveBody"),
            PrimaryButtonText = _text.Get("themePackRemove"),
            CloseButtonText = _text.Get("close"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed)
            return;

        var store = _themePackStore;
        if (store is null)
            return;
        try
        {
            bool wasActive = _appearance.ActiveThemePackId == id;
            if (!store.Uninstall(id))
                return;

            if (wasActive)
            {
                _appearance = _appearance with
                {
                    ActiveThemePackId = null,
                    UseLauncherIntro = false,
                    UseThemeColorOverride = false,
                    UseGameLoadingScreen = false,
                    SelectedKeySoundProfileId = null
                };
                _ = LauncherAppearanceFile.Save(_appearance);
            }
            RefreshInstalledThemePacks();
            ApplyAppearance();
            PreferencesPane.SetThemePackStatus(_text.Get("themePackRemoved"));
        }
        catch (Exception error) when (IsThemeStoreError(error) || error is InvalidDataException)
        {
            if (!_closed)
                PreferencesPane.SetThemePackStatus(_text.Get("themePackInstallFailed"), error: true);
        }
    }

    private void RefreshInstalledThemePacks()
    {
        var store = _themePackStore;
        if (store is null)
        {
            _installedThemePacks = Array.Empty<LauncherThemePack>();
            _activeThemePack = null;
            PreferencesPane.SetThemePacks(_installedThemePacks);
            ThemePlayback.SetPalette(_palette, _highContrast,
                _appearance.UseThemeColorOverride ? _activeThemePack?.DanmakuAccent : null);
            return;
        }

        try
        {
            _installedThemePacks = store.LoadInstalled();
            _themeStoreUnavailable = false;
        }
        catch (Exception error) when (IsThemeStoreError(error))
        {
            _installedThemePacks = Array.Empty<LauncherThemePack>();
            _themeStoreUnavailable = true;
            PreferencesPane.SetThemePackStatus(_text.Get("themePackInvalidInstalled"), error: true);
        }
        _activeThemePack = _installedThemePacks.FirstOrDefault(theme => theme.Id == _appearance.ActiveThemePackId);
        PreferencesPane.SetThemePacks(_installedThemePacks);
        ThemePlayback.SetPalette(_palette, _highContrast,
            _appearance.UseThemeColorOverride ? _activeThemePack?.DanmakuAccent : null);
    }
    private Task AnimateLauncherShellAsync(bool show)
    {
        StopShellStoryboard();
        if (_reduceMotion)
        {
            TitleBarContent.Opacity = ControlViewportOpacity(show);
            ContentViewport.Opacity = show ? 1 : 0;
            TitleBarTranslation().Y = 0;
            ContentTranslation().Y = 0;
            return Task.CompletedTask;
        }

        var titleTranslation = TitleBarTranslation();
        var contentTranslation = ContentTranslation();
        if (show)
        {
            TitleBarContent.Opacity = 0;
            ContentViewport.Opacity = 0;
            titleTranslation.Y = -12;
            contentTranslation.Y = 14;
        }

        var storyboard = new Storyboard();
        AddShellAnimation(storyboard, TitleBarContent, titleTranslation, show, -12);
        AddShellAnimation(storyboard, ContentViewport, contentTranslation, show, 14);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _shellTransitionCompletion = completion;
        storyboard.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_shellStoryboard, storyboard))
                return;
            _shellStoryboard = null;
            _shellTransitionCompletion = null;
            storyboard.Stop();
            TitleBarContent.Opacity = show ? 1 : 0;
            ContentViewport.Opacity = show ? 1 : 0;
            titleTranslation.Y = 0;
            contentTranslation.Y = 0;
            completion.TrySetResult();
        };
        _shellStoryboard = storyboard;
        storyboard.Begin();
        return completion.Task;
    }

    private static void AddShellAnimation(Storyboard storyboard, FrameworkElement element,
        TranslateTransform translation, bool show, double distance)
    {
        var fade = new DoubleAnimation
        {
            From = element.Opacity,
            To = show ? 1 : 0,
            Duration = TimeSpan.FromMilliseconds(show ? 300 : 220),
            EasingFunction = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn },
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var move = new DoubleAnimation
        {
            From = translation.Y,
            To = show ? 0 : distance,
            Duration = TimeSpan.FromMilliseconds(show ? 360 : 280),
            EasingFunction = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn },
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(move, translation);
        Storyboard.SetTargetProperty(move, "Y");
        storyboard.Children.Add(fade);
        storyboard.Children.Add(move);
    }

    private TranslateTransform TitleBarTranslation()
    {
        if (TitleBarContent.RenderTransform is TranslateTransform translation)
            return translation;
        translation = new TranslateTransform();
        TitleBarContent.RenderTransform = translation;
        return translation;
    }

    private TranslateTransform ContentTranslation()
    {
        if (ContentViewport.RenderTransform is TranslateTransform translation)
            return translation;
        translation = new TranslateTransform();
        ContentViewport.RenderTransform = translation;
        return translation;
    }

    private static double ControlViewportOpacity(bool show) => show ? 1 : 0;

    private void StopShellStoryboard()
    {
        _shellTransitionCompletion?.TrySetResult();
        _shellTransitionCompletion = null;
        _shellStoryboard?.Stop();
        _shellStoryboard = null;
    }

    private void Root_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args)
    {
        if (args.Key is not (VirtualKey.Escape or VirtualKey.Back))
            return;
        if (_launchLoadingScreenOpen || _inlineLaunchLoading)
        {
            args.Handled = true;
            PlayThemeSound("back");
            _ = ReturnFromLaunchLoadingAsync();
        }
    }

    private void InitializeThemeSounds()
    {
        PreferencesPane.BackNavigationRequested += (_, _) => PlayThemeSound("back");
        PreferencesPane.SliderProgressSoundRequested += (_, _) => PlayThemeSound("progress");
        AttachThemeSoundKeyScope(Root);
        Root.Loaded += (_, _) => AttachThemeSoundHandlers();
    }

    private void AttachThemeSoundKeyScope(UIElement scope)
    {
        if (_themeSoundKeyScopes.TryGetValue(scope, out _))
            return;
        _themeSoundKeyScopes.Add(scope, new object());
        scope.PreviewKeyDown += ThemeNavigation_PreviewKeyDown;
        scope.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler((_, _) => _pendingThemeKeySound = null), handledEventsToo: true);
    }

    private void ThemeNavigation_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Handled || _closed || Root.XamlRoot is not { } xamlRoot)
            return;

        _pendingThemeKeySound = null;
        var previousFocus = FocusManager.GetFocusedElement(xamlRoot) as DependencyObject;
        var source = args.OriginalSource as DependencyObject ?? previousFocus;
        var selector = FindThemeSoundSelector(source) ?? FindThemeSoundSelector(previousFocus);
        var combo = selector as ComboBox;
        var key = args.Key;
        bool isAlt = args.KeyStatus.IsMenuKeyDown;

        // Let Alt+Down open the combo before the settings pane handles Down as focus navigation.
        if (key == VirtualKey.Down && isAlt && combo is { IsEnabled: true, IsDropDownOpen: false })
        {
            args.Handled = true;
            combo.IsDropDownOpen = true;
            return;
        }

        if (combo is { IsDropDownOpen: true })
        {
            if (key == VirtualKey.Escape)
            {
                // Keep native Escape cancellation (including restoring any tentative selection).
                QueueThemeKeySound("back", () => !combo.IsDropDownOpen);
                return;
            }
            if (key == VirtualKey.Back && !combo.IsEditable)
            {
                args.Handled = true;
                combo.IsDropDownOpen = false;
                PlayThemeSound("back");
                return;
            }
        }

        if (isAlt || key is not (VirtualKey.Tab or VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down) ||
            (key is VirtualKey.Left or VirtualKey.Right && FindVisualAncestor<Slider>(source) is not null))
            return;

        int? previousIndex = selector?.SelectedIndex;
        bool dropdownWasOpen = combo?.IsDropDownOpen == true;
        QueueThemeKeySound("select", () =>
        {
            var currentFocus = FocusManager.GetFocusedElement(xamlRoot) as DependencyObject;
            if (combo is not null && combo.IsDropDownOpen != dropdownWasOpen)
            {
                // Opening has its own sound; closing with Tab counts only if focus leaves the combo.
                return dropdownWasOpen && key == VirtualKey.Tab && currentFocus is not null &&
                    !Equals(combo, FindThemeSoundSelector(currentFocus));
            }
            return (currentFocus is not null && !Equals(previousFocus, currentFocus)) ||
                selector?.SelectedIndex != previousIndex;
        });
    }

    private static Selector? FindThemeSoundSelector(DependencyObject? element) =>
        (FindVisualAncestor<SelectorItem>(element) is { } item
            ? ItemsControl.ItemsControlFromItemContainer(item) as Selector
            : null) ?? FindVisualAncestor<Selector>(element);

    private void QueueThemeKeySound(string actionId, Func<bool> didNavigate)
    {
        if (_appearance.SelectedKeySoundProfileId is not { } profileId || _activeThemePack is not { } theme)
            return;

        // Navigation may complete after PreviewKeyDown. Only the newest still-current input may speak.
        var request = new object();
        _pendingThemeKeySound = request;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed || !ReferenceEquals(_pendingThemeKeySound, request))
                return;
            _pendingThemeKeySound = null;
            if (ReferenceEquals(_activeThemePack, theme) && _appearance.SelectedKeySoundProfileId == profileId && didNavigate())
                PlayThemeSound(actionId);
        }))
            _pendingThemeKeySound = null;
    }

    private void ThemeCombo_DropDownOpened(object? sender, object args)
    {
        bool suppressOpenSound = ReferenceEquals(sender, RepositoryComboBox) && _suppressNextRepositoryPickerOpenSound;
        if (suppressOpenSound)
            _suppressNextRepositoryPickerOpenSound = false;
        else
            PlayThemeSound("selected");

        // Native drop-downs route keys through the popup tree, not always through Root.
        if (sender is ComboBox { XamlRoot: { } xamlRoot })
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
                if (popup.Child is { } child)
                    AttachThemeSoundKeyScope(child);
    }

    private void ThemeSound_Click(object sender, RoutedEventArgs args)
    {
        PlayThemeSound("selected");
    }

    private void SuppressNextRepositoryPickerOpenSound() =>
        _suppressNextRepositoryPickerOpenSound = !RepositoryComboBox.IsDropDownOpen;

    private void ThemeSlider_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (sender is not Slider { IsEnabled: true } slider)
            return;
        var point = args.GetCurrentPoint(slider);
        if (point.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse ||
            point.Properties.PointerUpdateKind == Microsoft.UI.Input.PointerUpdateKind.LeftButtonReleased)
            PlayThemeSound("progress");
    }

    private void ThemeSound_PointerEntered(object sender, PointerRoutedEventArgs args)
    {
        if (sender is Control control)
            _themePointerTargets.Add(control);
    }

    private void ThemeSound_PointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (sender is Control control)
            _themePointerTargets.Remove(control);
    }

    private void TrackThemeSoundPointer(Control control)
    {
        control.PointerEntered -= ThemeSound_PointerEntered;
        control.PointerEntered += ThemeSound_PointerEntered;
        control.PointerExited -= ThemeSound_PointerExited;
        control.PointerExited += ThemeSound_PointerExited;
    }

    private void AttachThemeSoundHandlers()
    {
        foreach (var control in FindThemeSoundTargets(Root))
        {
            switch (control)
            {
                case ButtonBase button:
                    string automationId = AutomationProperties.GetAutomationId(button);
                    button.Click -= ThemeSound_Click;
                    if (!ReferenceEquals(button, LaunchButton) &&
                        automationId != "SettingsBackButton" && button.Name != "BackButton")
                    {
                        button.Click += ThemeSound_Click;
                    }
                    break;
                case ComboBox combo:
                    combo.DropDownOpened -= ThemeCombo_DropDownOpened;
                    combo.DropDownOpened += ThemeCombo_DropDownOpened;
                    break;
                case Slider slider:
                    // The thumb/track can mark release handled before the slider sees it.
                    var release = _themeSliderReleaseHandler ??= ThemeSlider_PointerReleased;
                    slider.RemoveHandler(UIElement.PointerReleasedEvent, release);
                    slider.AddHandler(UIElement.PointerReleasedEvent, release, handledEventsToo: true);
                    break;
                case ToggleSwitch toggle:
                    toggle.Toggled -= ThemeToggle_Toggled;
                    toggle.Toggled += ThemeToggle_Toggled;
                    TrackThemeSoundPointer(toggle);
                    break;
            }
        }
    }

    private static IEnumerable<Control> FindThemeSoundTargets(DependencyObject root)
    {
        var visited = new HashSet<DependencyObject>();
        return Visit(root);

        IEnumerable<Control> Visit(DependencyObject element)
        {
            if (!visited.Add(element))
                yield break;
            if (element is Control control)
                yield return control;

            var content = element is UserControl pane ? pane.Content : (element as ContentControl)?.Content;
            if (content is UIElement child)
                foreach (var target in Visit(child))
                    yield return target;
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
                foreach (var target in Visit(VisualTreeHelper.GetChild(element, index)))
                    yield return target;
        }
    }

    private void ThemeToggle_Toggled(object sender, RoutedEventArgs args)
    {
        if (sender is ToggleSwitch { IsEnabled: true } toggle &&
            (toggle.FocusState != FocusState.Unfocused || _themePointerTargets.Contains(toggle)))
            PlayThemeSound("toggle");
    }

    private void PlayThemeSound(string actionId)
    {
        _pendingThemeKeySound = null;
        if (!_closed && _appearance.SelectedKeySoundProfileId is { } profileId)
            _themeSoundPlayer.Play(_activeThemePack, profileId, actionId);
    }

    private static T? FindVisualAncestor<T>(DependencyObject? start) where T : DependencyObject
    {
        for (var current = start; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is T match)
                return match;
        return null;
    }

    private async Task ReturnFromLaunchLoadingAsync()
    {
        if (_inlineLaunchLoading)
        {
            CancelInlineLaunchLoading();
            return;
        }
        if (!_launchLoadingScreenOpen)
            return;

        _launchLoadingScreenOpen = false;
        _themePreviewCancellation?.Cancel();
        _themePreviewCancellation?.Dispose();
        _themePreviewCancellation = null;
        await ThemePlayback.HideAsync();
        if (_closed)
            return;
        SetMainInteractive(true);
        LaunchButton.IsEnabled = true;
        await AnimateLauncherShellAsync(show: true);
        LaunchButton.Focus(FocusState.Programmatic);
    }
    private async Task PlayStartupThemeIntroAsync()
    {
        if (_closed || _hasProtocolActivation || PreferencesPane.IsOpen || !_appearance.UseLauncherIntro ||
            _activeThemePack is not { } theme ||
            (theme.LauncherIntroFrames.Count == 0 && theme.LauncherIntroVideo is null && !theme.SupportsLayeredScenePlayback))
            return;

        SetMainInteractive(false);
        try
        {
            await ThemePlayback.PlayLauncherIntroAsync(theme, _text.Get, _reduceMotion);
        }
        finally
        {
            if (!_closed && !_hasProtocolActivation && !PreferencesPane.IsOpen && !_launchLoadingScreenOpen)
            {
                SetMainInteractive(true);
                LaunchButton.Focus(FocusState.Programmatic);
            }
        }
    }
}
