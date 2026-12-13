using System.Text;
using LauncherVI.Ai;
using LauncherVI.Engine;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;
using Windows.UI.Core;
using VirtualKey = Windows.System.VirtualKey;

namespace LauncherVI;

public sealed partial class AiChatDrawerPane : UserControl
{
    private const double DefaultPaneWidth = 400;
    private double _paneWidth = DefaultPaneWidth;

    private readonly AiChatOrchestrator _orchestrator = new();
    private LauncherAiSettings _settings = LauncherAiSettings.Defaults;
    private AiQuotaStatus? _lastQuota;
    private Func<string, string> _text = static key => key;

    private bool _isOpen;
    private bool _isClosing;
    private bool _isStreaming;
    private bool _reduceMotion;
    private bool _highContrast;
    private AppearanceMotionEffects _motionEffects = AppearanceMotionEffects.Full;
    private SolidColorBrush? _paneSpeedTint;
    private Storyboard? _activeStoryboard;
    private int _animationGeneration;
    private Control? _returnFocus;
    private CancellationTokenSource? _turnCts;
    private string _statusActionKind = "settings";
    private AiErrorContext? _pendingErrorContext;

    internal event EventHandler? Dismissed;
    internal event EventHandler? OpenAiSettingsRequested;
    internal event EventHandler? OpenAccountSettingsRequested;
    internal event EventHandler<string>? SoundRequested;

    internal bool IsOpen => _isOpen;

    public AiChatDrawerPane()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateAdaptiveWidth();
        UpdateAdaptiveWidth();
        PaneTranslation.X = _paneWidth;
        LauncherAiSettingsStore.SettingsChanged += (_, updated) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _settings = updated;
                UpdateHeaderBadges();
            });
        };
    }

    internal void BindProtocolDispatch(Action<LauncherProtocolRequest> dispatch)
    {
        _orchestrator.LocalProtocolDispatch = req => DispatcherQueue.TryEnqueue(() => dispatch(req));
    }

    internal void ApplyLocalization(LauncherText text)
    {
        _text = text.Get;
        string T(string key, string fallback)
        {
            string v = _text(key);
            return string.IsNullOrEmpty(v) || string.Equals(v, key, StringComparison.Ordinal) ? fallback : v;
        }

        WelcomeTitleText.Text = T("aiDrawerWelcomeTitle", "Launcher VI AI 助手");
        WelcomeSubtitleText.Text = T("aiDrawerWelcomeSubtitle", "可直接诊断启动报错、检查着色器缓存、调整启动器设置或查询官网公开资料。");
        QuickPrompt1.Content = T("aiQuickPromptDiagnose", "诊断启动报错/掉帧");
        QuickPrompt2.Content = T("aiQuickPromptSettings", "查看当前启动器配置");
        QuickPrompt3.Content = T("aiQuickPromptShaders", "检查着色器缓存");
        QuickPrompt4.Content = T("aiQuickPromptDirs", "打开目录设置页");
        InputBox.PlaceholderText = T("aiDrawerInputPlaceholder", "输入问题…（Enter 发送，Shift+Enter 换行）");
        ToolTipService.SetToolTip(NewChatButton, T("aiDrawerNewChat", "新对话"));
        ToolTipService.SetToolTip(OpenSettingsButton, T("aiDrawerSettings", "AI 设置"));
        ToolTipService.SetToolTip(CloseButton, T("close", "关闭"));
        AutomationProperties.SetName(NewChatButton, T("aiDrawerNewChat", "新对话"));
        AutomationProperties.SetName(OpenSettingsButton, T("aiDrawerSettings", "AI 设置"));
        AutomationProperties.SetName(CloseButton, T("close", "关闭"));
        UpdateHeaderBadges();
    }

    internal void ApplyPalette(
        Brush surface, Brush line, Brush title, Brush text, Brush muted,
        Brush accent, Brush accentSoft, Brush accentText,
        bool isDark, bool highContrast, Brush? accentStrong = null, Brush? onAccentSoft = null)
    {
        _highContrast = highContrast;
        SetBrush("AiSurfaceBrush", surface);
        SetBrush("AiCardBrush", surface);
        SetBrush("AiLineBrush", line);
        SetBrush("AiTitleBrush", title);
        SetBrush("AiTextBrush", text);
        SetBrush("AiMutedBrush", muted);
        SetBrush("AiAccentBrush", accent);
        SetBrush("AiAccentStrongBrush", accentStrong ?? accent);
        SetBrush("AiAccentSoftBrush", accentSoft);
        SetBrush("AiOnAccentSoftBrush", onAccentSoft ?? accent);
        SetBrush("AiAccentTextBrush", accentText);

        Color surfaceColor = surface is SolidColorBrush sb ? sb.Color : (isDark ? Color.FromArgb(255, 24, 20, 30) : Color.FromArgb(255, 252, 248, 251));
        PaneAcrylic.TintColor = surfaceColor;
        PaneAcrylic.TintOpacity = highContrast ? 1.0 : (isDark ? 0.86 : 0.84);
        PaneAcrylic.TintLuminosityOpacity = highContrast ? 1.0 : (isDark ? 0.90 : 0.94);
        PaneAcrylic.FallbackColor = surfaceColor;
        ApplySurfaceTint();
    }

    internal void SetMotionEffects(AppearanceMotionEffects effects)
    {
        _motionEffects = effects;
        ApplySurfaceTint();
    }

    internal void SetReduceMotion(bool reduceMotion) => _reduceMotion = reduceMotion;

    internal void ApplyCornerStyle(bool rounded)
    {
        PaneSurface.CornerRadius = rounded ? new CornerRadius(12, 0, 0, 12) : new CornerRadius(0);
        var ctrl = new CornerRadius(rounded ? 8 : 0);
        InputBox.CornerRadius = ctrl;
        SendOrStopButton.CornerRadius = ctrl;
        foreach (var chip in new[] { QuickPrompt1, QuickPrompt2, QuickPrompt3, QuickPrompt4 })
            chip.CornerRadius = ctrl;
    }

    internal void Open(Control returnFocus, bool reduceMotion)
    {
        _returnFocus = returnFocus;
        _reduceMotion = reduceMotion;
        _settings = LauncherAiSettingsStore.Load();
        UpdateHeaderBadges();

        if (_isOpen && !_isClosing)
        {
            InputBox.Focus(FocusState.Programmatic);
            return;
        }

        _isOpen = true;
        _isClosing = false;
        Visibility = Visibility.Visible;
        UpdateAdaptiveWidth();
        AnimateDrawer(show: true);
        if (_settings.Mode == AiServiceMode.Official)
            _ = RefreshHeaderQuotaAsync();
        UpdatePendingErrorBanner();
        InputBox.Focus(FocusState.Programmatic);
    }

    internal async Task OpenWithErrorContextAsync(AiErrorContext context, Control returnFocus, bool reduceMotion)
    {
        Open(returnFocus, reduceMotion);
        _settings = LauncherAiSettingsStore.Load();
        UpdateHeaderBadges();

        bool ready;
        if (_settings.Mode == AiServiceMode.Custom)
        {
            ready = !string.IsNullOrWhiteSpace(_settings.CustomBaseUrl) && !string.IsNullOrWhiteSpace(_settings.CustomModel);
        }
        else
        {
            ready = AiOfficialAccessPolicy.CanSendOfficialRequest(LauncherAuth.IsSignedIn, _lastQuota);
        }

        if (!ready)
        {
            _pendingErrorContext = context;
            UpdatePendingErrorBanner();
            if (_settings.Mode == AiServiceMode.Official && AiOfficialAccessPolicy.IsOfficialModelLocked(LauncherAuth.IsSignedIn))
                ShowErrorInfoBar("auth_required", "请先登录启动器账号解锁官方模型，或切换自定义 API 后点击下方「继续诊断刚才的报错」。", null);
            else if (_settings.Mode == AiServiceMode.Custom)
                ShowErrorInfoBar("missing_model", "请先完成自定义 API 配置，完成后点击下方「继续诊断刚才的报错」。", null);
            return;
        }

        _pendingErrorContext = null;
        PendingErrorInfoBar.IsOpen = false;
        CancelActiveTurn();
        _orchestrator.ClearHistory();
        MessagesPanel.Children.Clear();
        InputBox.Text = AiErrorContextFormatter.FormatDiagnosticPrompt(context);
        await SendCurrentInputAsync().ConfigureAwait(true);
    }

    private void UpdatePendingErrorBanner()
    {
        if (_pendingErrorContext is { } ctx)
        {
            PendingErrorInfoBar.Message = $"报错：{AiErrorContextFormatter.SanitizeText(ctx.Title, 80)}";
            PendingErrorInfoBar.IsOpen = true;
        }
        else
        {
            PendingErrorInfoBar.IsOpen = false;
        }
    }

    private void ResumeErrorDiagnoseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingErrorContext is { } ctx)
            _ = OpenWithErrorContextAsync(ctx, _returnFocus ?? this, _reduceMotion);
    }

    internal void Toggle(Control returnFocus, bool reduceMotion)
    {
        if (_isOpen && !_isClosing)
            Dismiss();
        else
            Open(returnFocus, reduceMotion);
    }

    internal void NotifyAccountStateChanged()
    {
        _settings = LauncherAiSettingsStore.Load();
        if (!LauncherAuth.IsSignedIn)
            _lastQuota = null;
        UpdateHeaderBadges();
        if (_isOpen && !_isClosing && _settings.Mode == AiServiceMode.Official)
            _ = RefreshHeaderQuotaAsync();
    }

    internal void Dismiss()
    {
        if (!_isOpen || _isClosing)
            return;
        _isClosing = true;
        AnimateDrawer(show: false);
    }

    private void UpdateAdaptiveWidth()
    {
        double avail = ActualWidth;
        _paneWidth = avail > 0 ? Math.Clamp(avail - 28, 320, 420) : DefaultPaneWidth;
        PaneSurface.Width = _paneWidth;
        if (!_isOpen)
            PaneTranslation.X = _paneWidth;
    }

    private void ApplySurfaceTint()
    {
        bool useAcrylic = !_highContrast && _motionEffects == AppearanceMotionEffects.Full;
        if (useAcrylic)
        {
            if (!ReferenceEquals(PaneSurface.Background, PaneAcrylic))
                PaneSurface.Background = PaneAcrylic;
            return;
        }
        _paneSpeedTint ??= new SolidColorBrush();
        _paneSpeedTint.Color = LauncherPalette.OpaqueSpeedTint(PaneAcrylic);
        if (!ReferenceEquals(PaneSurface.Background, _paneSpeedTint))
            PaneSurface.Background = _paneSpeedTint;
    }

    private void AnimateDrawer(bool show)
    {
        int gen = ++_animationGeneration;
        _activeStoryboard?.Stop();
        _activeStoryboard = null;

        if (_reduceMotion)
        {
            OverlayRoot.Opacity = show ? 1 : 0;
            PaneTranslation.X = show ? 0 : _paneWidth;
            FinishDrawerAnimation(show, gen);
            return;
        }

        var sb = new Storyboard();
        var fade = new DoubleAnimation
        {
            To = show ? 1 : 0,
            Duration = TimeSpan.FromMilliseconds(show ? 180 : 140),
            EasingFunction = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn }
        };
        Storyboard.SetTarget(fade, OverlayRoot);
        Storyboard.SetTargetProperty(fade, "Opacity");
        sb.Children.Add(fade);

        var slide = new DoubleAnimation
        {
            To = show ? 0 : _paneWidth,
            Duration = TimeSpan.FromMilliseconds(show ? 220 : 170),
            EasingFunction = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn }
        };
        Storyboard.SetTarget(slide, PaneTranslation);
        Storyboard.SetTargetProperty(slide, "X");
        sb.Children.Add(slide);

        sb.Completed += (_, _) =>
        {
            if (gen == _animationGeneration)
                FinishDrawerAnimation(show, gen);
        };
        _activeStoryboard = sb;
        sb.Begin();
    }

    private void FinishDrawerAnimation(bool show, int gen)
    {
        if (gen != _animationGeneration)
            return;
        _activeStoryboard = null;
        if (!show)
        {
            _isOpen = false;
            _isClosing = false;
            Visibility = Visibility.Collapsed;
            Dismissed?.Invoke(this, EventArgs.Empty);
            _returnFocus?.Focus(FocusState.Programmatic);
        }
    }

    private async Task RefreshHeaderQuotaAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var q = await AiProtocolClient.GetOfficialQuotaAsync(cts.Token).ConfigureAwait(true);
            _lastQuota = q;
            UpdateHeaderBadges();
            if (q.Silenced || string.Equals(q.ErrorCode, "ai_abuse_silenced", StringComparison.Ordinal))
                ShowErrorInfoBar("ai_abuse_silenced", q.ErrorMessage ?? "因再次触发滥用检测，官方 AI 已自动静默 3 天。", q);
            else if (q.Banned || string.Equals(q.ErrorCode, "ai_quota_abuse_banned", StringComparison.Ordinal))
                ShowErrorInfoBar("ai_quota_abuse_banned", q.ErrorMessage ?? "官方 AI 已因连续触顶暂时停用。", q);
            else if (string.Equals(q.ErrorCode, "auth_required", StringComparison.Ordinal))
                ShowErrorInfoBar("auth_required", "请先登录启动器账号以使用官方 AI（哦鲸鲸），或切换为自定义 API。", q);
            else
                InlineStatusInfoBar.IsOpen = false;
        }
        catch
        {
            // Non-fatal background refresh.
        }
    }

    private void UpdateHeaderBadges()
    {
        if (_settings.Mode == AiServiceMode.Official)
        {
            OfficialDisclosureBanner.Visibility = Visibility.Visible;
            bool locked = AiOfficialAccessPolicy.IsOfficialModelLocked(LauncherAuth.IsSignedIn);
            string persona = _lastQuota?.PersonaName is { Length: > 0 } p ? p : "哦鲸鲸";
            if (locked)
            {
                ModeBadgeText.Text = $"🔒 {persona} · 官方 AI（登录后解锁）";
                QuotaBadgeText.Text = "请先登录启动器账号解锁官方模型，或切换自定义 API";
                QuotaBadgeText.Visibility = Visibility.Visible;
                InputBox.IsEnabled = false;
                SendOrStopButton.IsEnabled = false;
                return;
            }

            bool blockedByModeration = _lastQuota is { Silenced: true } or { Banned: true };
            InputBox.IsEnabled = !blockedByModeration;
            SendOrStopButton.IsEnabled = !blockedByModeration;
            if (_lastQuota is { Silenced: true })
            {
                ModeBadgeText.Text = $"🔇 {persona} · 已自动静默";
                string until = string.IsNullOrWhiteSpace(_lastQuota.SilencedUntil) ? "3 天后" : _lastQuota.SilencedUntil;
                QuotaBadgeText.Text = $"自动静默至 {until} · 可切换自定义 API";
                QuotaBadgeText.Visibility = Visibility.Visible;
            }
            else if (_lastQuota is { Ok: true, IsUnlimited: true })
            {
                ModeBadgeText.Text = $"{persona} · {_lastQuota.UnlimitedBadgeLabel}";
                QuotaBadgeText.Text = $"今日已用 {_lastQuota.UsedTokens:N0} tokens · {_lastQuota.UnlimitedBadgeLabel}";
                QuotaBadgeText.Visibility = Visibility.Visible;
            }
            else if (_lastQuota is { Ok: true })
            {
                ModeBadgeText.Text = $"{persona} · 官方 AI";
                QuotaBadgeText.Text = $"今日剩余 {_lastQuota.RemainingTokens:N0} / {_lastQuota.DailyTokenLimit:N0} tokens";
                QuotaBadgeText.Visibility = Visibility.Visible;
            }
            else if (_lastQuota is { Banned: true })
            {
                ModeBadgeText.Text = $"{persona} · 官方 AI（已暂停）";
                QuotaBadgeText.Text = "官方 AI 已暂停 · 可切换自定义 API";
                QuotaBadgeText.Visibility = Visibility.Visible;
            }
            else
            {
                ModeBadgeText.Text = $"{persona} · 官方 AI";
                QuotaBadgeText.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            OfficialDisclosureBanner.Visibility = Visibility.Collapsed;
            InputBox.IsEnabled = true;
            SendOrStopButton.IsEnabled = true;
            string model = string.IsNullOrWhiteSpace(_settings.CustomModel) ? "未配置模型" : _settings.CustomModel;
            ModeBadgeText.Text = $"自定义 AI · {model}";
            QuotaBadgeText.Text = $"{_settings.CustomProtocol} · BYOK 无官方限额";
            QuotaBadgeText.Visibility = Visibility.Visible;
        }
    }

    private void Pane_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && _isOpen && !_isClosing)
        {
            e.Handled = true;
            SoundRequested?.Invoke(this, "back");
            Dismiss();
        }
    }

    private void Backdrop_Tapped(object sender, TappedRoutedEventArgs e)
    {
        SoundRequested?.Invoke(this, "back");
        Dismiss();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        SoundRequested?.Invoke(this, "back");
        Dismiss();
    }

    private void OpenSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        OpenAiSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void InlineStatusActionButton_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        if (_statusActionKind == "account")
            OpenAccountSettingsRequested?.Invoke(this, EventArgs.Empty);
        else
            OpenAiSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void NewChatButton_Click(object sender, RoutedEventArgs e)
    {
        CancelActiveTurn();
        _orchestrator.ClearHistory();
        MessagesPanel.Children.Clear();
        MessagesPanel.Visibility = Visibility.Collapsed;
        EmptyStatePanel.Visibility = Visibility.Visible;
        InlineStatusInfoBar.IsOpen = false;
    }

    private void QuickPrompt_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Content is string prompt && !string.IsNullOrWhiteSpace(prompt))
        {
            InputBox.Text = prompt;
            _ = SendCurrentInputAsync();
        }
    }

    private void InputBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            bool shiftDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                .HasFlag(CoreVirtualKeyStates.Down);
            if (!shiftDown)
            {
                e.Handled = true;
                if (!_isStreaming)
                    _ = SendCurrentInputAsync();
            }
        }
    }

    private void SendOrStopButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isStreaming)
        {
            CancelActiveTurn();
            return;
        }
        _ = SendCurrentInputAsync();
    }

    private async Task SendCurrentInputAsync()
    {
        string text = InputBox.Text.Trim();
        if (text.Length == 0 || _isStreaming)
            return;

        _settings = LauncherAiSettingsStore.Load();
        UpdateHeaderBadges();
        if (_settings.Mode == AiServiceMode.Official &&
            AiOfficialAccessPolicy.IsOfficialModelLocked(LauncherAuth.IsSignedIn))
        {
            ShowErrorInfoBar("auth_required", "请先登录启动器账号解锁官方模型（哦鲸鲸），或切换为自定义 API。", null);
            return;
        }
        InlineStatusInfoBar.IsOpen = false;

        InputBox.Text = string.Empty;
        EmptyStatePanel.Visibility = Visibility.Collapsed;
        MessagesPanel.Visibility = Visibility.Visible;

        AppendUserBubble(text);
        var (assistantBubbleText, toolStack) = AppendAssistantBubblePlaceholder();
        var streamedBuffer = new StringBuilder();
        var toolBadges = new Dictionary<string, TextBlock>(StringComparer.Ordinal);

        SetStreamingState(true);
        _turnCts = new CancellationTokenSource();
        var ct = _turnCts.Token;

        try
        {
            var callbacks = new AiTurnCallbacks
            {
                OnTextDelta = chunk => DispatcherQueue.TryEnqueue(() =>
                {
                    streamedBuffer.Append(chunk);
                    assistantBubbleText.Text = streamedBuffer.ToString();
                    ScrollToBottom();
                }),
                OnToolUpdate = update => DispatcherQueue.TryEnqueue(() =>
                {
                    string prefix = !update.IsCompleted
                        ? "⋯"
                        : update.ToolName == "delete_repository"
                            ? "⚠"
                            : update.Ok ? "✓" : "✕";
                    string label = $"{prefix} {update.ToolName} · {update.Summary}";
                    if (!toolBadges.TryGetValue(update.ToolName, out var tb))
                    {
                        var card = new Border
                        {
                            Padding = new Thickness(9, 5, 9, 5),
                            CornerRadius = new CornerRadius(6),
                            Background = (Brush)Resources["AiSurfaceBrush"],
                            BorderBrush = (Brush)Resources["AiLineBrush"],
                            BorderThickness = new Thickness(1)
                        };
                        tb = new TextBlock
                        {
                            FontSize = 11.5,
                            Foreground = (Brush)Resources["AiMutedBrush"],
                            TextWrapping = TextWrapping.Wrap,
                            Text = label
                        };
                        card.Child = tb;
                        toolStack.Visibility = Visibility.Visible;
                        toolStack.Children.Add(card);
                        toolBadges[update.ToolName] = tb;
                    }
                    else
                    {
                        tb.Text = label;
                    }
                    ScrollToBottom();
                }),
                OnQuotaUpdated = quota => DispatcherQueue.TryEnqueue(() =>
                {
                    _lastQuota = quota;
                    UpdateHeaderBadges();
                }),
                OnModeration = mod => DispatcherQueue.TryEnqueue(() =>
                {
                    if (string.Equals(mod.Action, "silence", StringComparison.OrdinalIgnoreCase))
                    {
                        _lastQuota = (_lastQuota ?? new AiQuotaStatus()) with
                        {
                            Silenced = true,
                            SilencedUntil = mod.SilencedUntil,
                            LastAbuseReason = mod.Reason
                        };
                        UpdateHeaderBadges();
                        ShowErrorInfoBar("ai_abuse_silenced",
                            string.IsNullOrWhiteSpace(mod.Message) ? $"因再次触发官方 AI 滥用检测，已自动静默 {mod.SilenceDays} 天。" : mod.Message,
                            _lastQuota);
                    }
                    else
                    {
                        _statusActionKind = "settings";
                        InlineStatusInfoBar.Severity = InfoBarSeverity.Warning;
                        string reasonPart = string.IsNullOrWhiteSpace(mod.Reason) ? string.Empty : $"{mod.Reason}。";
                        InlineStatusInfoBar.Title = "⚠ 哦鲸鲸发出滥用警告";
                        InlineStatusInfoBar.Message = string.IsNullOrWhiteSpace(mod.Message)
                            ? $"⚠ 哦鲸鲸发出滥用警告：{reasonPart}再次触发将自动静默 {mod.SilenceDays} 天。"
                            : mod.Message;
                        InlineStatusActionButton.Content = "去配置自定义 API";
                        InlineStatusInfoBar.IsOpen = true;
                    }
                })
            };

            await _orchestrator.SendUserMessageAsync(text, _settings, callbacks, ct).ConfigureAwait(true);

            if (streamedBuffer.Length == 0 && toolStack.Children.Count == 0)
                assistantBubbleText.Text = "（模型未返回文本内容）";
        }
        catch (OperationCanceledException)
        {
            if (streamedBuffer.Length == 0)
                assistantBubbleText.Text = "（已停止生成）";
        }
        catch (AiApiException apiEx)
        {
            if (apiEx.QuotaStatus is not null)
            {
                _lastQuota = apiEx.QuotaStatus;
                UpdateHeaderBadges();
            }
            ShowErrorInfoBar(apiEx.ErrorCode, apiEx.Message, apiEx.QuotaStatus);
            if (streamedBuffer.Length == 0)
                assistantBubbleText.Text = $"请求未完成：{apiEx.Message}";
        }
        catch (Exception ex)
        {
            ShowErrorInfoBar("error", ex.Message, null);
            if (streamedBuffer.Length == 0)
                assistantBubbleText.Text = $"发生错误：{ex.Message}";
        }
        finally
        {
            SetStreamingState(false);
            _turnCts?.Dispose();
            _turnCts = null;
            ScrollToBottom();
        }
    }

    private void ShowErrorInfoBar(string code, string message, AiQuotaStatus? quota)
    {
        if (code == "auth_required")
        {
            _statusActionKind = "account";
            InlineStatusInfoBar.Severity = InfoBarSeverity.Informational;
            InlineStatusInfoBar.Title = "需要登录账号";
            InlineStatusInfoBar.Message = message;
            InlineStatusActionButton.Content = "登录账号";
        }
        else if (code == "ai_abuse_silenced")
        {
            _statusActionKind = "settings";
            InlineStatusInfoBar.Severity = InfoBarSeverity.Error;
            InlineStatusInfoBar.Title = "官方 AI 已自动静默 3 天";
            string until = quota?.SilencedUntil is { Length: > 0 } u ? $"（至 {u}）" : string.Empty;
            InlineStatusInfoBar.Message = $"{message}{until} 期间无法发送官方 AI 消息，可随时切换为自定义 API（BYOK）。";
            InlineStatusActionButton.Content = "去配置自定义 API";
        }
        else if (code == "ai_machine_banned")
        {
            _statusActionKind = "settings";
            InlineStatusInfoBar.Severity = InfoBarSeverity.Error;
            InlineStatusInfoBar.Title = "当前设备（机器码）已被禁止使用官方 AI";
            InlineStatusInfoBar.Message = $"{message}（仅禁用官方 AI，不影响正常登录与使用）如需继续使用，请切换为自定义 API（BYOK）。";
            InlineStatusActionButton.Content = "去配置自定义 API";
        }
        else if (code == "ai_ip_banned")
        {
            _statusActionKind = "settings";
            InlineStatusInfoBar.Severity = InfoBarSeverity.Error;
            InlineStatusInfoBar.Title = "当前 IP 已被禁止使用官方 AI";
            InlineStatusInfoBar.Message = $"{message}（仅禁用官方 AI，不影响正常登录与使用）如需继续使用，请切换为自定义 API（BYOK）。";
            InlineStatusActionButton.Content = "去配置自定义 API";
        }
        else if (code == "ai_abuse_banned")
        {
            _statusActionKind = "settings";
            InlineStatusInfoBar.Severity = InfoBarSeverity.Error;
            InlineStatusInfoBar.Title = "账号已被禁止使用官方 AI 功能";
            InlineStatusInfoBar.Message = $"{message}（仅禁用官方 AI，不影响正常登录与使用）如需继续使用，请切换为自定义 API（BYOK）。";
            InlineStatusActionButton.Content = "去配置自定义 API";
        }
        else if (code == "ai_quota_abuse_banned")
        {
            _statusActionKind = "settings";
            InlineStatusInfoBar.Severity = InfoBarSeverity.Error;
            InlineStatusInfoBar.Title = "官方 AI 已暂时停用";
            string until = quota?.BannedUntil is { Length: > 0 } u ? $"（至 {u}）" : string.Empty;
            InlineStatusInfoBar.Message = $"{message}{until} 可立即切换为自定义 API（BYOK）。";
            InlineStatusActionButton.Content = "去配置自定义 API";
        }
        else if (code == "daily_quota_exceeded")
        {
            _statusActionKind = "settings";
            InlineStatusInfoBar.Severity = InfoBarSeverity.Warning;
            InlineStatusInfoBar.Title = "今日官方免费额度已用完";
            InlineStatusInfoBar.Message = $"{message}（注意：连续 3 天触顶将暂停官方 AI 7 天）。";
            InlineStatusActionButton.Content = "去配置自定义 API";
        }
        else
        {
            _statusActionKind = "settings";
            InlineStatusInfoBar.Severity = InfoBarSeverity.Warning;
            InlineStatusInfoBar.Title = "AI 请求受限或配置异常";
            InlineStatusInfoBar.Message = message;
            InlineStatusActionButton.Content = "去配置自定义 API";
        }
        InlineStatusInfoBar.IsOpen = true;
    }

    private void AppendUserBubble(string text)
    {
        var border = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            MaxWidth = 310,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(10, 10, 2, 10),
            Background = (Brush)Resources["AiAccentSoftBrush"],
            Child = new TextBlock
            {
                Text = text,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Foreground = (Brush)Resources["AiOnAccentSoftBrush"]
            }
        };
        MessagesPanel.Children.Add(border);
        ScrollToBottom();
    }

    private (TextBlock Text, StackPanel ToolStack) AppendAssistantBubblePlaceholder()
    {
        var toolStack = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
        var textBlock = new TextBlock
        {
            Text = "思考中…",
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Foreground = (Brush)Resources["AiTextBrush"]
        };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(toolStack);
        content.Children.Add(textBlock);

        var border = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = 336,
            Padding = new Thickness(12, 9, 12, 9),
            CornerRadius = new CornerRadius(10, 10, 10, 2),
            Background = (Brush)Resources["AiCardBrush"],
            BorderBrush = (Brush)Resources["AiLineBrush"],
            BorderThickness = new Thickness(1),
            Child = content
        };
        MessagesPanel.Children.Add(border);
        ScrollToBottom();
        return (textBlock, toolStack);
    }

    private void SetStreamingState(bool streaming)
    {
        _isStreaming = streaming;
        SendOrStopIcon.Glyph = streaming ? "\uE71A" : "\uE724";
        ToolTipService.SetToolTip(SendOrStopButton, streaming ? "停止生成" : "发送");
    }

    private void CancelActiveTurn()
    {
        if (_turnCts is not null)
        {
            try { _turnCts.Cancel(); } catch { }
        }
    }

    private void ScrollToBottom()
    {
        ChatScrollViewer.UpdateLayout();
        ChatScrollViewer.ChangeView(null, ChatScrollViewer.ScrollableHeight, null, disableAnimation: true);
    }

    private void SetBrush(string key, Brush source)
    {
        if (Resources[key] is SolidColorBrush target && source is SolidColorBrush src)
            target.Color = src.Color;
    }
}
