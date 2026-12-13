using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LauncherVI.Ai;
using LauncherVI.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace LauncherVI;

public sealed partial class AiIntegrationPane : UserControl
{
    private LauncherAiSettings _settings = LauncherAiSettings.Defaults;
    private Func<string, string> _text = static key => key;
    private bool _syncing;
    private CancellationTokenSource? _opCts;

    internal event EventHandler? AccountLoginRequested;
    internal event EventHandler<LauncherAiSettings>? SettingsChanged;

    public AiIntegrationPane()
    {
        InitializeComponent();
        RefreshLocalMcpAndSkillsPaths();
    }

    internal Control[] FocusStops() =>
    [
        OfficialModeRadio, CustomModeRadio,
        RefreshQuotaButton, GoLoginButton,
        ProtocolComboBox, BaseUrlBox, ApiKeyBox, ModelComboBox, FetchModelsButton, SaveCustomButton, TestConnectionButton,
        ShowQuickButtonToggle, AllowToolsToggle, AllowWebsiteMcpToggle,
        CopyLocalMcpButton, TestLocalMcpButton, OpenSkillsDirButton
    ];

    internal void ApplyPalette(
        Brush card, Brush line, Brush text, Brush muted,
        Brush accent, Brush accentSoft, Brush? onAccentSoft = null, Brush? surface = null)
    {
        SetBrush("PaneCardBrush", card);
        SetBrush("PaneLineBrush", line);
        SetBrush("PaneTextBrush", text);
        SetBrush("PaneMutedBrush", muted);
        SetBrush("PaneAccentBrush", accent);
        SetBrush("PaneAccentSoftBrush", accentSoft);
        SetBrush("PaneOnAccentSoftBrush", onAccentSoft ?? accent);
        SetBrush("PaneSurfaceBrush", surface ?? card);
    }

    internal void ApplyCornerRadius(CornerRadius controlRadius)
    {
        bool rounded = controlRadius.TopLeft > 0;
        var cardRadius = new CornerRadius(rounded ? 10 : 0);
        foreach (var border in new[] { ModeCard, GuardrailsCard, McpCard })
            border.CornerRadius = cardRadius;
        foreach (Control c in new Control[]
        {
            RefreshQuotaButton, GoLoginButton, SwitchToCustomFromBanButton,
            PresetDeepSeekButton, PresetOpenAiButton, PresetAnthropicButton, PresetGeminiButton, PresetOllamaButton,
            ProtocolComboBox, BaseUrlBox, ApiKeyBox, ClearApiKeyButton, ModelComboBox, FetchModelsButton,
            SaveCustomButton, TestConnectionButton,
            CopyLocalMcpButton, TestLocalMcpButton, CopyRemotePrimaryButton, CopyRemoteMirrorButton, OpenSkillsDirButton
        })
        {
            c.CornerRadius = controlRadius;
        }
    }

    internal void ApplyLocalization(LauncherText text)
    {
        _text = text.Get;
        string T(string key, string fallback)
        {
            string v = _text(key);
            return string.IsNullOrEmpty(v) || string.Equals(v, key, StringComparison.Ordinal) ? fallback : v;
        }

        ModeCardTitle.Text = T("aiModeCardTitle", "AI 服务模式");
        ModeCardHint.Text = T("aiModeCardHint", "选择官网托管的官方 AI（哦鲸鲸），或接入你自己的 API 密钥（BYOK，本地 DPAPI 加密存储）。");
        OfficialModeRadio.Content = T("aiModeOfficial", "官方 AI（哦鲸鲸 · 免费额度）");
        CustomModeRadio.Content = T("aiModeCustom", "自定义 API（BYOK · 无官方限额）");
        RefreshQuotaButton.Content = T("aiRefreshQuota", "刷新额度");
        GoLoginButton.Content = T("aiGoLogin", "前往账号登录");
        SwitchToCustomFromBanButton.Content = T("aiSwitchToCustom", "切换为自定义 API");

        PresetsLabel.Text = T("aiPresetsLabel", "快速预设");
        ProtocolLabel.Text = T("aiProtocolLabel", "接口协议");
        BaseUrlLabel.Text = T("aiBaseUrlLabel", "Base URL");
        ApiKeyLabel.Text = T("aiApiKeyLabel", "API Key");
        ClearApiKeyButton.Content = T("aiClearKey", "清除密钥");
        ApiKeyHint.Text = T("aiApiKeyHint", "使用 Windows DPAPI（CurrentUser）加密落盘，绝不明文保存、不写入日志、不向 MCP 暴露。");
        ModelLabel.Text = T("aiModelLabel", "模型名称");
        FetchModelsButton.Content = T("aiFetchModels", "拉取模型");
        SaveCustomButton.Content = T("aiSaveConfig", "保存配置");
        TestConnectionButton.Content = T("aiTestConnection", "测试连接");

        GuardrailsCardTitle.Text = T("aiGuardrailsTitle", "助手开关与安全护栏");
        ShowQuickButtonLabel.Text = T("aiShowQuickButtonLabel", "在主界面显示 AI 助手快捷按钮（设置齿轮左侧）");
        ShowQuickButtonHint.Text = T("aiShowQuickButtonHint", "开启后可在主界面一键呼出右侧亚克力 AI 对话抽屉。");
        AllowToolsLabel.Text = T("aiAllowToolsLabel", "允许 AI 调用启动器工具");
        AllowToolsHint.Text = T("aiAllowToolsHint", "复用内置 13 个 MCP 工具；修改设置自动创建 .bak 备份，删除仓库强制弹出原生确认窗。");
        AllowWebsiteMcpLabel.Text = T("aiAllowWebsiteMcpLabel", "允许 AI 查询官网公开资料（FPS / 排障 / 工坊）");
        AllowWebsiteMcpHint.Text = T("aiAllowWebsiteMcpHint", "通过只读 Remote MCP（vi.ramirinko.top/mcp 及镜像回退）获取最新公开信息。");

        McpCardTitle.Text = T("aiMcpCardTitle", "MCP 外部 AI 接入与内置 Skill");
        McpCardHint.Text = T("aiMcpCardHint", "可将 Launcher VI 直接接入 Claude Desktop、Cursor、Antigravity 等支持 MCP 的外部 AI 客户端。");
        LocalMcpLabel.Text = T("aiLocalMcpLabel", "本地启动器 MCP（LauncherVI.exe --mcp）");
        CopyLocalMcpButton.Content = T("aiCopyJson", "一键复制 JSON");
        TestLocalMcpButton.Content = T("aiTestMcpHandshake", "测试 MCP 握手");
        RemoteMcpLabel.Text = T("aiRemoteMcpLabel", "官网公开只读 Remote MCP");
        CopyRemotePrimaryButton.Content = T("aiCopyUrl", "复制");
        CopyRemoteMirrorButton.Content = T("aiCopyUrl", "复制");
        SkillsDirLabel.Text = T("aiSkillsDirLabel", "内置 Skill 目录");
        OpenSkillsDirButton.Content = T("aiOpenDir", "打开目录");
    }

    internal void Refresh()
    {
        _settings = LauncherAiSettingsStore.Load();
        SyncControlsFromSettings();
        RefreshLocalMcpAndSkillsPaths();
        if (_settings.Mode == AiServiceMode.Official)
            _ = RefreshOfficialQuotaAsync();
    }

    internal void NotifyAccountStateChanged()
    {
        _settings = LauncherAiSettingsStore.Load();
        if (_settings.Mode == AiServiceMode.Official)
            _ = RefreshOfficialQuotaAsync();
    }

    private void SyncControlsFromSettings()
    {
        _syncing = true;
        try
        {
            OfficialModeRadio.IsChecked = _settings.Mode == AiServiceMode.Official;
            CustomModeRadio.IsChecked = _settings.Mode == AiServiceMode.Custom;
            OfficialPanel.Visibility = _settings.Mode == AiServiceMode.Official ? Visibility.Visible : Visibility.Collapsed;
            CustomPanel.Visibility = _settings.Mode == AiServiceMode.Custom ? Visibility.Visible : Visibility.Collapsed;

            ProtocolComboBox.SelectedIndex = _settings.CustomProtocol switch
            {
                AiCustomProtocol.Anthropic => 1,
                AiCustomProtocol.Gemini => 2,
                _ => 0
            };
            BaseUrlBox.Text = _settings.CustomBaseUrl;
            ApiKeyBox.Password = string.Empty;
            ApiKeyBox.PlaceholderText = _settings.HasCustomApiKey
                ? "已通过 DPAPI 加密保存（留空保持不变，输入新值可覆盖）"
                : "输入 API Key（Ollama 本地可留空）";
            ClearApiKeyButton.IsEnabled = _settings.HasCustomApiKey;
            ModelComboBox.Text = _settings.CustomModel;

            ShowQuickButtonToggle.IsOn = _settings.ShowHomeQuickButton;
            AllowToolsToggle.IsOn = _settings.AllowLauncherTools;
            AllowWebsiteMcpToggle.IsOn = _settings.AllowWebsiteMcp;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RefreshLocalMcpAndSkillsPaths()
    {
        string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "LauncherVI.exe");
        string escaped = JsonEncodedText.Encode(exePath).ToString();
        LocalMcpJsonBox.Text = $"{{\n  \"mcpServers\": {{\n    \"launcher-vi\": {{\n      \"command\": \"{escaped}\",\n      \"args\": [\"--mcp\"]\n    }}\n  }}\n}}";

        string skillsPath = Path.Combine(AppContext.BaseDirectory, ".agents", "skills");
        SkillsDirBox.Text = skillsPath;
    }

    private async Task RefreshOfficialQuotaAsync()
    {
        CancelPendingOp();
        _opCts = new CancellationTokenSource();
        var ct = _opCts.Token;

        RefreshQuotaButton.IsEnabled = false;
        OfficialQuotaSummaryText.Text = "正在查询官方 AI 额度…";
        OfficialModelMetaText.Text = string.Empty;
        OfficialResetText.Text = string.Empty;
        OfficialAuthInfoBar.IsOpen = false;
        OfficialBannedInfoBar.IsOpen = false;
        OfficialStreakInfoBar.IsOpen = false;

        try
        {
            AiQuotaStatus status = await AiProtocolClient.GetOfficialQuotaAsync(ct).ConfigureAwait(true);
            if (ct.IsCancellationRequested)
                return;
            RenderOfficialQuota(status);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            RefreshQuotaButton.IsEnabled = true;
        }
    }

    private void RenderOfficialQuota(AiQuotaStatus q)
    {
        if (AiOfficialAccessPolicy.IsOfficialModelLocked(LauncherAuth.IsSignedIn) ||
            string.Equals(q.ErrorCode, "auth_required", StringComparison.Ordinal))
        {
            OfficialModelLockIcon.Glyph = "\uE72E"; // Lock
            OfficialModelTitleText.Text = "官方模型 · 哦鲸鲸（已锁定）";
            OfficialModelStatusText.Text = "请先登录启动器账号解锁官方模型";
            OfficialModelBadgeText.Text = "🔒 登录后解锁";
            OfficialModelRow.Opacity = 0.78;

            OfficialAuthInfoBar.Title = "请先登录启动器账号解锁官方模型";
            OfficialAuthInfoBar.Message = "官方 AI（哦鲸鲸）严格要求登录启动器账号后使用，未登录状态下已锁定不可发送；或可切换为自定义 API（BYOK）。";
            OfficialAuthInfoBar.IsOpen = true;
            OfficialQuotaSummaryText.Text = "未登录账号 · 官方模型已锁定";
            OfficialQuotaProgress.Visibility = Visibility.Collapsed;
            OfficialQuotaProgress.Value = 0;
            OfficialResetText.Text = string.Empty;
            return;
        }

        OfficialModelLockIcon.Glyph = "\uE785"; // Unlock
        OfficialModelRow.Opacity = 1.0;

        if (q.IsUnlimited && q.Ok)
        {
            string badge = q.UnlimitedBadgeLabel;
            OfficialModelTitleText.Text = string.IsNullOrWhiteSpace(q.Model)
                ? $"官方模型 · {q.PersonaName}"
                : $"官方模型 · {q.PersonaName} ({q.Model})";
            OfficialModelStatusText.Text = $"已解锁 · 享有{badge}特权（免每日上限与 3 天触顶封禁）";
            OfficialModelBadgeText.Text = badge;

            OfficialQuotaSummaryText.Text = $"{q.PersonaName} · 今日已用 {q.UsedTokens:N0} tokens（{badge}）";
            OfficialModelMetaText.Text = string.IsNullOrWhiteSpace(q.Model)
                ? $"状态：{(q.Enabled ? "运行中" : "管理员暂未开放")}"
                : $"当前模型：{q.Model} · {(q.Enabled ? "运行中" : "暂未开放")}";
            OfficialQuotaProgress.Visibility = Visibility.Collapsed;
            OfficialResetText.Text = $"已豁免每日额度上限与连续触顶封禁（按 {q.Timezone} 统计今日用量）";
            return;
        }

        OfficialModelTitleText.Text = string.IsNullOrWhiteSpace(q.Model)
            ? $"官方模型 · {q.PersonaName}"
            : $"官方模型 · {q.PersonaName} ({q.Model})";
        OfficialModelStatusText.Text = q.Banned ? "当前已暂停，可切换自定义 API" : "已登录解锁 · 每日免费额度";
        OfficialModelBadgeText.Text = q.Banned ? "已暂停" : "已解锁";

        if (string.Equals(q.ErrorCode, "ai_machine_banned", StringComparison.Ordinal))
        {
            OfficialBannedInfoBar.Title = "当前设备（机器码）已被禁止使用官方 AI";
            OfficialBannedInfoBar.Message = string.IsNullOrWhiteSpace(q.ErrorMessage)
                ? "当前设备因滥用已被禁止访问官方 AI 功能（不影响正常登录与使用）。你可以切换为自定义 API（BYOK）直连个人接口。"
                : q.ErrorMessage;
            OfficialBannedInfoBar.IsOpen = true;
        }
        else if (string.Equals(q.ErrorCode, "ai_ip_banned", StringComparison.Ordinal))
        {
            OfficialBannedInfoBar.Title = "当前 IP 已被禁止访问官方 AI";
            OfficialBannedInfoBar.Message = string.IsNullOrWhiteSpace(q.ErrorMessage)
                ? "当前网络 IP 因滥用已被禁止访问官方 AI 功能（不影响正常登录与使用）。你可以切换为自定义 API（BYOK）直连个人接口。"
                : q.ErrorMessage;
            OfficialBannedInfoBar.IsOpen = true;
        }
        else if (string.Equals(q.ErrorCode, "ai_abuse_banned", StringComparison.Ordinal))
        {
            OfficialBannedInfoBar.Title = "账号已被禁止使用官方 AI 功能";
            OfficialBannedInfoBar.Message = string.IsNullOrWhiteSpace(q.ErrorMessage)
                ? "该账号因违反官方 AI 使用规范已被禁用官方 AI（不影响正常登录、弹幕与工坊）。你可以切换为自定义 API（BYOK）。"
                : q.ErrorMessage;
            OfficialBannedInfoBar.IsOpen = true;
        }
        else if (q.Silenced || string.Equals(q.ErrorCode, "ai_abuse_silenced", StringComparison.Ordinal))
        {
            OfficialBannedInfoBar.Title = "官方 AI 已自动静默 3 天";
            string until = string.IsNullOrWhiteSpace(q.SilencedUntil) ? "3 天后" : q.SilencedUntil;
            string reasonPart = string.IsNullOrWhiteSpace(q.LastAbuseReason) ? string.Empty : $"（原因：{q.LastAbuseReason}）";
            OfficialBannedInfoBar.Message = $"因多次触发官方 AI 滥用检测{reasonPart}，已自动静默至 {until}。你可以切换为自定义 API（BYOK）。";
            OfficialBannedInfoBar.IsOpen = true;
        }
        else if (q.Banned || string.Equals(q.ErrorCode, "ai_quota_abuse_banned", StringComparison.Ordinal))
        {
            OfficialBannedInfoBar.Title = "官方 AI 已暂时停用";
            string until = string.IsNullOrWhiteSpace(q.BannedUntil) ? $"{q.BanDurationDays} 天后" : q.BannedUntil;
            OfficialBannedInfoBar.Message = $"因连续 {q.BanThresholdDays} 天耗尽官方免费额度，官方 AI 已暂停至 {until}。你可以随时切换为自定义 API（BYOK）继续使用。";
            OfficialBannedInfoBar.IsOpen = true;
        }
        else if (q.AbuseWarnCount > 0 && !q.Exempt)
        {
            string reasonPart = string.IsNullOrWhiteSpace(q.LastAbuseReason) ? string.Empty : $"（{q.LastAbuseReason}）";
            OfficialStreakInfoBar.Title = $"⚠ 哦鲸鲸发出滥用警告（当前 {q.AbuseWarnCount} 次）";
            OfficialStreakInfoBar.Message = $"官方 AI 检测到疑似滥用行为{reasonPart}，再次触发将自动静默官方 AI 3 天。";
            OfficialStreakInfoBar.IsOpen = true;
        }
        else if (q.ConsecutiveCapDays > 0 && !q.Exempt)
        {
            OfficialStreakInfoBar.Title = $"连续触顶提醒（第 {q.ConsecutiveCapDays}/{q.BanThresholdDays} 天）";
            OfficialStreakInfoBar.Message = $"连续 {q.BanThresholdDays} 天耗尽官方每日免费额度将自动暂停官方 AI {q.BanDurationDays} 天，建议高频使用时切换为自定义 API。";
            OfficialStreakInfoBar.IsOpen = true;
        }

        if (!q.Ok && !q.Banned)
        {
            OfficialQuotaSummaryText.Text = string.IsNullOrWhiteSpace(q.ErrorMessage) ? "暂时无法获取官方 AI 额度" : q.ErrorMessage;
            OfficialQuotaProgress.Visibility = Visibility.Collapsed;
            OfficialQuotaProgress.Value = 0;
            return;
        }

        long limit = Math.Max(1, q.DailyTokenLimit);
        double pct = Math.Clamp((double)q.UsedTokens / limit * 100.0, 0, 100);
        OfficialQuotaProgress.Visibility = Visibility.Visible;
        OfficialQuotaProgress.Value = pct;
        OfficialQuotaSummaryText.Text = $"{q.PersonaName} · 今日已用 {q.UsedTokens:N0} / {q.DailyTokenLimit:N0} tokens（剩余 {q.RemainingTokens:N0}）";
        OfficialModelMetaText.Text = string.IsNullOrWhiteSpace(q.Model)
            ? $"状态：{(q.Enabled ? "已启用" : "管理员暂未开放")}"
            : $"当前模型：{q.Model} · {(q.Enabled ? "运行中" : "暂未开放")}";
        OfficialResetText.Text = string.IsNullOrWhiteSpace(q.ResetAt)
            ? $"每日额度按 {q.Timezone} 零点重置"
            : $"下次额度重置时间：{q.ResetAt}（{q.Timezone}）";
    }

    private void ModeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing)
            return;
        var mode = CustomModeRadio.IsChecked == true ? AiServiceMode.Custom : AiServiceMode.Official;
        if (mode == _settings.Mode)
            return;
        CommitSettings(_settings with { Mode = mode });
        SyncControlsFromSettings();
        if (mode == AiServiceMode.Official)
            _ = RefreshOfficialQuotaAsync();
    }

    private void SwitchToCustom_Click(object sender, RoutedEventArgs e)
    {
        CommitSettings(_settings with { Mode = AiServiceMode.Custom });
        SyncControlsFromSettings();
    }

    private void GoLoginButton_Click(object sender, RoutedEventArgs e) =>
        AccountLoginRequested?.Invoke(this, EventArgs.Empty);

    private void RefreshQuotaButton_Click(object sender, RoutedEventArgs e) =>
        _ = RefreshOfficialQuotaAsync();

    private void PresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string id)
            return;
        var preset = LauncherAiSettings.Presets.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        if (preset is null)
            return;

        _syncing = true;
        try
        {
            ProtocolComboBox.SelectedIndex = preset.Protocol switch
            {
                AiCustomProtocol.Anthropic => 1,
                AiCustomProtocol.Gemini => 2,
                _ => 0
            };
            BaseUrlBox.Text = preset.BaseUrl;
            ModelComboBox.Text = preset.SuggestedModel;
        }
        finally
        {
            _syncing = false;
        }
        SaveCustomFieldsFromUi(showStatus: true, statusMessage: $"已应用 {preset.DisplayName} 预设并保存。");
    }

    private void ProtocolComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing)
            return;
        SaveCustomFieldsFromUi(showStatus: false);
    }

    private void CustomField_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_syncing)
            return;
        SaveCustomFieldsFromUi(showStatus: false);
    }

    private void SaveCustomButton_Click(object sender, RoutedEventArgs e) =>
        SaveCustomFieldsFromUi(showStatus: true, statusMessage: "自定义 API 配置已加密保存（含 .bak 备份）。");

    private void ClearApiKeyButton_Click(object sender, RoutedEventArgs e)
    {
        ApiKeyBox.Password = string.Empty;
        CommitSettings(_settings with { CustomApiKeyProtected = string.Empty });
        SyncControlsFromSettings();
        ShowCustomStatus("已清除本地保存的 API Key。");
    }

    private LauncherAiSettings BuildDraftFromUi()
    {
        var proto = ProtocolComboBox.SelectedIndex switch
        {
            1 => AiCustomProtocol.Anthropic,
            2 => AiCustomProtocol.Gemini,
            _ => AiCustomProtocol.OpenAi
        };
        var draft = _settings with
        {
            CustomProtocol = proto,
            CustomBaseUrl = BaseUrlBox.Text.Trim(),
            CustomModel = (ModelComboBox.Text ?? string.Empty).Trim()
        };
        if (!string.IsNullOrWhiteSpace(ApiKeyBox.Password))
            draft = draft.WithPlaintextApiKey(ApiKeyBox.Password);
        return draft;
    }

    private void SaveCustomFieldsFromUi(bool showStatus, string? statusMessage = null)
    {
        bool hadNewPassword = !string.IsNullOrWhiteSpace(ApiKeyBox.Password);
        var updated = BuildDraftFromUi();
        CommitSettings(updated);
        if (hadNewPassword)
            SyncControlsFromSettings();
        if (showStatus && !string.IsNullOrWhiteSpace(statusMessage))
            ShowCustomStatus(statusMessage);
    }

    private async void FetchModelsButton_Click(object sender, RoutedEventArgs e)
    {
        SaveCustomFieldsFromUi(showStatus: false);
        CancelPendingOp();
        _opCts = new CancellationTokenSource();
        var ct = _opCts.Token;

        FetchModelsButton.IsEnabled = false;
        ShowCustomStatus("正在拉取模型列表…");
        try
        {
            string key = _settings.GetDecryptedApiKey();
            IReadOnlyList<string> models = await AiProtocolClient.FetchModelsAsync(_settings, key, ct).ConfigureAwait(true);
            if (ct.IsCancellationRequested)
                return;

            string current = ModelComboBox.Text;
            ModelComboBox.Items.Clear();
            foreach (string m in models)
                ModelComboBox.Items.Add(m);
            if (!string.IsNullOrWhiteSpace(current))
                ModelComboBox.Text = current;
            else if (models.Count > 0)
                ModelComboBox.Text = models[0];

            ShowCustomStatus(models.Count > 0 ? $"已拉取 {models.Count} 个模型。" : "接口返回了空模型列表，可手动输入模型名。");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowCustomStatus($"拉取模型失败：{ex.Message}");
        }
        finally
        {
            FetchModelsButton.IsEnabled = true;
        }
    }

    private async void TestConnectionButton_Click(object sender, RoutedEventArgs e)
    {
        SaveCustomFieldsFromUi(showStatus: false);
        CancelPendingOp();
        _opCts = new CancellationTokenSource();
        var ct = _opCts.Token;

        TestConnectionButton.IsEnabled = false;
        ShowCustomStatus("正在测试连接…");
        try
        {
            string key = _settings.GetDecryptedApiKey();
            var result = await AiProtocolClient.TestConnectionAsync(_settings, key, ct).ConfigureAwait(true);
            if (ct.IsCancellationRequested)
                return;
            ShowCustomStatus(result.Ok
                ? $"连接成功（{result.LatencyMs} ms）：{result.Summary}"
                : $"连接失败（{result.LatencyMs} ms）：{result.Summary}");
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            TestConnectionButton.IsEnabled = true;
        }
    }

    private void GuardrailToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing)
            return;
        CommitSettings(_settings with
        {
            ShowHomeQuickButton = ShowQuickButtonToggle.IsOn,
            AllowLauncherTools = AllowToolsToggle.IsOn,
            AllowWebsiteMcp = AllowWebsiteMcpToggle.IsOn
        });
    }

    private void CopyLocalMcpButton_Click(object sender, RoutedEventArgs e)
    {
        CopyToClipboard(LocalMcpJsonBox.Text);
        ShowMcpStatus("已复制本地 MCP JSON 配置到剪贴板。");
    }

    private void CopyUrlButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string url)
        {
            CopyToClipboard(url);
            ShowMcpStatus($"已复制 {url}");
        }
    }

    private async void TestLocalMcpButton_Click(object sender, RoutedEventArgs e)
    {
        TestLocalMcpButton.IsEnabled = false;
        ShowMcpStatus("正在执行 LauncherVI --mcp 握手测试…");
        try
        {
            string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "LauncherVI.exe");
            string result = await Task.Run(() => RunMcpHandshake(exePath)).ConfigureAwait(true);
            ShowMcpStatus(result);
        }
        catch (Exception ex)
        {
            ShowMcpStatus($"MCP 握手失败：{ex.Message}");
        }
        finally
        {
            TestLocalMcpButton.IsEnabled = true;
        }
    }

    private static string RunMcpHandshake(string exePath)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "--mcp",
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardInputEncoding = new UTF8Encoding(false)
            }
        };
        proc.Start();
        proc.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2024-11-05\",\"capabilities\":{},\"clientInfo\":{\"name\":\"launcher-self-test\",\"version\":\"1.0\"}}}");
        proc.StandardInput.Flush();
        proc.StandardInput.Close();

        string? line = proc.StandardOutput.ReadLine();
        if (!proc.WaitForExit(4000))
        {
            try { proc.Kill(); } catch { }
        }

        if (string.IsNullOrWhiteSpace(line))
            return "MCP 握手无响应（stdout 为空）。";

        if (JsonNode.Parse(line) is JsonObject obj && obj["result"] is JsonObject res &&
            res["serverInfo"] is JsonObject info)
        {
            string name = info["name"]?.GetValue<string>() ?? "launcher-vi";
            string ver = info["version"]?.GetValue<string>() ?? "?";
            string proto = res["protocolVersion"]?.GetValue<string>() ?? "?";
            return $"MCP 握手成功：{name} v{ver}（protocol {proto}）";
        }
        return "MCP 握手返回异常 JSON。";
    }

    private void OpenSkillsDirButton_Click(object sender, RoutedEventArgs e)
    {
        string path = SkillsDirBox.Text;
        try
        {
            if (Directory.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            else
                ShowMcpStatus($"目录尚不存在：{path}");
        }
        catch (Exception ex)
        {
            ShowMcpStatus($"打开目录失败：{ex.Message}");
        }
    }

    private void CommitSettings(LauncherAiSettings updated)
    {
        _settings = LauncherAiSettingsStore.Save(updated);
        SettingsChanged?.Invoke(this, _settings);
    }

    private void ShowCustomStatus(string message)
    {
        CustomStatusText.Text = message;
        CustomStatusText.Visibility = Visibility.Visible;
    }

    private void ShowMcpStatus(string message)
    {
        McpHandshakeStatusText.Text = message;
        McpHandshakeStatusText.Visibility = Visibility.Visible;
    }

    private static void CopyToClipboard(string text)
    {
        var dp = new DataPackage();
        dp.SetText(text);
        Clipboard.SetContent(dp);
    }

    private void CancelPendingOp()
    {
        if (_opCts is not null)
        {
            try { _opCts.Cancel(); } catch { }
            _opCts.Dispose();
            _opCts = null;
        }
    }

    private void SetBrush(string key, Brush source)
    {
        if (Resources[key] is SolidColorBrush target && source is SolidColorBrush src)
            target.Color = src.Color;
    }
}
