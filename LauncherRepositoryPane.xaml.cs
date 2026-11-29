using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace LauncherVI;

public sealed partial class LauncherRepositoryPane : UserControl
{
    private static readonly string[] RepositoryNames =
    ["VIctory-NVIDIA", "VIctory-7900XTX", "AnyXboxX", "VIctory-Belobug-AMD", "DexNom/VIctory", "naixue2233/Yuk1-nvdia-gta6"];

    private readonly List<RepositoryRow> _rows = [];
    private readonly List<Control> _focusStops = [];
    private bool _isLocalMenuOpen;
    private readonly DispatcherTimer _demoTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromMilliseconds(2600) };
    private Func<string, string> _text = FallbackText;
    private Storyboard? _sectionStoryboard;
    private Storyboard? _noticeStoryboard;
    private bool _showSaves;
    private bool _hasSelectedSection;
    private bool _reduceMotion;
    private bool _demoRunning;
    private double _demoProgress;
    private RepositoryRow? _demoRow;
    private string? _actionNoticeKey;
    private Brush _cardBrush = null!;
    private Brush _lineBrush = null!;
    private Brush _titleBrush = null!;
    private Brush _textBrush = null!;
    private Brush _mutedBrush = null!;
    private Brush _accentBrush = null!;
    private Brush _accentSoftBrush = null!;
    private Brush _onAccentSoftBrush = null!;

    public LauncherRepositoryPane()
    {
        InitializeComponent();
        _cardBrush = (Brush)Resources["RepositoryCardBrush"];
        _lineBrush = (Brush)Resources["RepositoryLineBrush"];
        _titleBrush = (Brush)Resources["RepositoryTitleBrush"];
        _textBrush = (Brush)Resources["RepositoryTextBrush"];
        _mutedBrush = (Brush)Resources["RepositoryMutedBrush"];
        _accentBrush = (Brush)Resources["RepositoryAccentBrush"];
        _accentSoftBrush = (Brush)Resources["RepositoryAccentSoftBrush"];
        _onAccentSoftBrush = (Brush)Resources["RepositoryOnAccentSoftBrush"];
        _focusStops.Add(DemoCancelButton);
        LocalActionsPreviewUpdateButton.Click += (_, _) => ShowActionNotice("repositoryUpdatePreviewTooltip");
        _focusStops.Add(LocalActionsPreviewUpdateButton);
        _focusStops.Add(LocalActionsPreviewMoreButton);
        BuildRepositoryRows();
        LocalActionsPreviewMenu.Opening += (_, _) => _isLocalMenuOpen = true;
        LocalActionsPreviewMenu.Closed += (_, _) => _isLocalMenuOpen = false;
        ApplyLocalization(FallbackText);
        _demoTimer.Tick += DemoTimer_Tick;
        _noticeTimer.Tick += NoticeTimer_Tick;
        ApplyPalette(_cardBrush, _lineBrush, _titleBrush, _textBrush, _mutedBrush,
            _accentBrush, _accentSoftBrush, _onAccentSoftBrush);
    }

    internal bool IsMenuOpen => _isLocalMenuOpen;

    internal Control? FindHorizontalStop(Control focused, int direction)
    {
        if (ReferenceEquals(focused, LocalActionsPreviewUpdateButton) && direction > 0)
            return LocalActionsPreviewMoreButton;
        if (ReferenceEquals(focused, LocalActionsPreviewMoreButton) && direction < 0)
            return LocalActionsPreviewUpdateButton;
        foreach (var row in _rows)
        {
            if (row.UpdateButton is null)
                continue;
            if (ReferenceEquals(focused, row.UpdateButton) && direction > 0)
                return row.InstallButton;
            if (ReferenceEquals(focused, row.InstallButton) && direction < 0)
                return row.UpdateButton;
        }
        return null;
    }

    internal void ShowSection(bool showSaves, bool reduceMotion)
    {
        _reduceMotion = reduceMotion;
        if (_hasSelectedSection && _showSaves == showSaves)
            return;

        _sectionStoryboard?.Stop();
        _sectionStoryboard = null;
        var first = !_hasSelectedSection;
        var previousSaves = _showSaves;
        if (!first)
        {
            var selected = previousSaves ? SavesSection : RepositoriesSection;
            var hidden = previousSaves ? RepositoriesSection : SavesSection;
            selected.Visibility = Visibility.Visible;
            selected.Opacity = 1;
            hidden.Visibility = Visibility.Collapsed;
            hidden.Opacity = 1;
            (previousSaves ? SavesHeaderMotion : RepositoryHeaderMotion).Y = 0;
            (previousSaves ? RepositoryHeaderMotion : SavesHeaderMotion).Y = 0;
        }
        var incoming = showSaves ? SavesSection : RepositoriesSection;
        var incomingMotion = showSaves ? SavesHeaderMotion : RepositoryHeaderMotion;
        var outgoing = first ? null : previousSaves ? SavesSection : RepositoriesSection;
        var outgoingMotion = previousSaves ? SavesHeaderMotion : RepositoryHeaderMotion;
        _showSaves = showSaves;
        _hasSelectedSection = true;
        PaneScroller.ChangeView(null, 0, null, true);
        incoming.IsHitTestVisible = true;
        if (outgoing is not null)
            outgoing.IsHitTestVisible = false;

        if (reduceMotion)
        {
            if (outgoing is not null)
            {
                outgoing.Visibility = Visibility.Collapsed;
                outgoing.Opacity = 1;
                outgoingMotion.Y = 0;
            }
            incoming.Visibility = Visibility.Visible;
            incoming.Opacity = 1;
            incomingMotion.Y = 0;
            return;
        }

        incoming.Visibility = Visibility.Visible;
        incoming.Opacity = 0;
        incomingMotion.Y = 8;
        var storyboard = new Storyboard();
        if (outgoing is not null)
        {
            AddAnimation(storyboard, outgoing, "Opacity", 1, 0, 0, 150, 0);
            AddAnimation(storyboard, outgoingMotion, "Y", 0, -5, 0, 180, 0);
        }
        AddAnimation(storyboard, incoming, "Opacity", 0, 1, first ? 0 : 65, 240, 0);
        AddAnimation(storyboard, incomingMotion, "Y", 8, 0, first ? 0 : 65, 290, 0);
        storyboard.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_sectionStoryboard, storyboard))
                return;
            if (outgoing is not null)
            {
                outgoing.Visibility = Visibility.Collapsed;
                outgoing.Opacity = 1;
                outgoingMotion.Y = 0;
            }
            incoming.Opacity = 1;
            incomingMotion.Y = 0;
            storyboard.Stop();
            _sectionStoryboard = null;
        };
        _sectionStoryboard = storyboard;
        storyboard.Begin();
    }

    internal void ApplyLocalization(Func<string, string> text)
    {
        _text = text ?? FallbackText;
        RepositoryHeading.Text = Get("repositoryHeading");
        RepositoryDescription.Text = Get("repositoryDescription");
        DemoBannerTitle.Text = Get("repositoryDemoBannerTitle");
        DemoBannerBody.Text = Get("repositoryDemoBannerBody");
        LocalRepositoryHeading.Text = Get("repositoryLocalHeading");
        LocalRepositoryCount.Text = Get("repositoryLocalCount");
        LocalRepositoryEmptyTitle.Text = Get("repositoryLocalEmptyTitle");
        LocalRepositoryEmptyBody.Text = Get("repositoryLocalEmptyBody");
        LocalActionsPreviewTitle.Text = Get("repositoryLocalActionsPreviewTitle");
        LocalActionsPreviewBody.Text = Get("repositoryLocalActionsPreviewBody");
        string menuLabel = Get("repositoryLocalActionsPreviewTooltip");
        ToolTipService.SetToolTip(LocalActionsPreviewMoreButton, menuLabel);
        AutomationProperties.SetName(LocalActionsPreviewMoreButton, menuLabel);
        LocalActionsPreviewUpdateButton.Content = Get("repositoryUpdatePreviewAction");
        ToolTipService.SetToolTip(LocalActionsPreviewUpdateButton, Get("repositoryUpdatePreviewTooltip"));
        LocalPreviewMoveUpItem.Text = Get("repositoryMoveUpAction");
        LocalPreviewMoveDownItem.Text = Get("repositoryMoveDownAction");
        LocalPreviewUninstallItem.Text = Get("repositoryUninstallAction");
        CandidatesHeading.Text = Get("repositoryCandidatesHeading");
        CandidatesDescription.Text = Get("repositoryCandidatesDescription");
        DemoProgressTitle.Text = Get("repositoryDemoProgressTitle");
        DemoCancelText.Text = Get("repositoryDemoCancel");
        AutomationProperties.SetName(DemoCancelButton, DemoCancelText.Text);
        SavesHeading.Text = Get("savesHeading");
        SavesDescription.Text = Get("savesDescription");
        SavesUnavailableTitle.Text = Get("savesUnavailableTitle");
        SavesUnavailableBody.Text = Get("savesUnavailableBody");
        SavesEmptyTitle.Text = Get("savesEmptyTitle");
        SavesEmptyBody.Text = Get("savesEmptyBody");
        SavesBrowseButton.Content = Get("savesBrowsePreviewAction");
        SavesActionNoticeText.Text = Get("savesBrowsePreviewUnavailable");

        foreach (var row in _rows)
        {
            row.Status.Text = Get("repositoryStatusUnknown");
            ToolTipService.SetToolTip(row.InstallButton, Get("repositoryInstallTooltip"));
            AutomationProperties.SetName(row.InstallButton, string.Format(Get("repositoryInstallActionFormat"), row.Name));
            if (row.UpdateButton is not null)
            {
                row.UpdateButton.Content = Get("repositoryUpdatePreviewAction");
                ToolTipService.SetToolTip(row.UpdateButton, Get("repositoryUpdatePreviewTooltip"));
                AutomationProperties.SetName(row.UpdateButton,
                    $"{Get("repositoryUpdatePreviewAction")} · {Get("repositoryUpdatePreviewTooltip")}");
            }
        }
        if (_actionNoticeKey is not null)
            ActionNoticeText.Text = Get(_actionNoticeKey);
        UpdateDemoRowText();
        UpdateDemoProgressText();
    }

    internal void ApplyPalette(Brush card, Brush line, Brush title, Brush text, Brush muted,
        Brush accent, Brush accentSoft, Brush onAccentSoft)
    {
        _cardBrush = card;
        _lineBrush = line;
        _titleBrush = title;
        _textBrush = text;
        _mutedBrush = muted;
        _accentBrush = accent;
        _accentSoftBrush = accentSoft;
        _onAccentSoftBrush = onAccentSoft;

        RepositoryHeading.Foreground = title;
        RepositoryDescription.Foreground = muted;
        DemoBanner.Background = accentSoft;
        DemoBanner.BorderBrush = line;
        DemoBannerTitle.Foreground = onAccentSoft;
        DemoBannerBody.Foreground = onAccentSoft;
        DemoBannerIcon.Foreground = onAccentSoft;
        LocalRepositoryHeading.Foreground = text;
        LocalRepositoryCount.Foreground = onAccentSoft;
        LocalRepositoryCountBadge.Background = accentSoft;
        LocalRepositoryEmptyTitle.Foreground = muted;
        LocalRepositoryEmptyBody.Foreground = muted;
        LocalRepositoryIcon.Foreground = accent;
        LocalActionsPreviewCard.Background = card;
        LocalActionsPreviewCard.BorderBrush = line;
        LocalActionsPreviewTitle.Foreground = text;
        LocalActionsPreviewBody.Foreground = muted;
        foreach (var button in new[] { LocalActionsPreviewUpdateButton, LocalActionsPreviewMoreButton, SavesBrowseButton })
        {
            button.Background = accentSoft;
            button.Foreground = onAccentSoft;
            SetFocusBrushes(button, accent, accentSoft);
        }
        SavesActionNoticeText.Foreground = accent;
        CandidatesHeading.Foreground = title;
        CandidatesDescription.Foreground = muted;
        DemoProgressCard.Background = card;
        DemoProgressCard.BorderBrush = line;
        DemoProgressTitle.Foreground = text;
        DemoProgressStep.Foreground = muted;
        DemoProgressPercent.Foreground = accent;
        DemoProgressBar.Foreground = accent;
        DemoCancelButton.BorderBrush = line;
        DemoCancelButton.Foreground = muted;
        ActionNotice.Background = accentSoft;
        ActionNotice.BorderBrush = line;
        ActionNoticeText.Foreground = onAccentSoft;
        SavesHeading.Foreground = title;
        SavesDescription.Foreground = muted;
        SavesStatusCard.Background = card;
        SavesStatusCard.BorderBrush = line;
        SavesUnavailableTitle.Foreground = text;
        SavesUnavailableBody.Foreground = muted;
        SavesIcon.Foreground = accent;
        SavesEmptyCard.Background = card;
        SavesEmptyCard.BorderBrush = line;
        SavesEmptyTitle.Foreground = muted;
        SavesEmptyBody.Foreground = muted;

        foreach (var row in _rows)
        {
            row.Card.Background = card;
            row.Card.BorderBrush = line;
            row.NameText.Foreground = text;
            row.Status.Foreground = muted;
            row.RepositoryIcon.Foreground = accent;
            row.InstallButton.Background = accentSoft;
            row.InstallIcon.Foreground = onAccentSoft;
            if (row.UpdateButton is not null)
            {
                row.UpdateButton.Background = accentSoft;
                row.UpdateButton.Foreground = onAccentSoft;
                SetFocusBrushes(row.UpdateButton, accent, accentSoft);
            }
            row.DemoStatus.Foreground = accent;
            row.DemoBar.Foreground = accent;
            SetFocusBrushes(row.InstallButton, accent, accentSoft);
        }
        SetFocusBrushes(DemoCancelButton, accent, accentSoft);
    }

    internal Control[] FocusStops() => _showSaves ? [SavesBrowseButton]
        : _focusStops.Where(control => control.IsEnabled && control.Visibility == Visibility.Visible && control.IsTabStop).ToArray();

    private void BuildRepositoryRows()
    {
        for (var index = 0; index < RepositoryNames.Length; index++)
        {
            var row = new RepositoryRow(RepositoryNames[index], showUpdatePreview: index == 0);
            row.InstallButton.Click += (_, _) => StartMemoryDemo(row);
            if (row.UpdateButton is not null)
                row.UpdateButton.Click += (_, _) => ShowActionNotice("repositoryUpdatePreviewTooltip");
            row.RootGrid.SizeChanged += (_, args) => ConfigureResponsiveRow(row, args.NewSize.Width);
            RepositoryListPanel.Children.Add(row.Card);
            _rows.Add(row);
            if (row.UpdateButton is not null)
                _focusStops.Add(row.UpdateButton);
            _focusStops.Add(row.InstallButton);
        }
    }

    private void LocalPreviewAction_Click(object sender, RoutedEventArgs args) =>
        ShowActionNotice("repositoryActionUnavailable");

    private void SavesBrowseButton_Click(object sender, RoutedEventArgs args)
    {
        SavesActionNoticeText.Visibility = Visibility.Visible;
        if (_reduceMotion)
        {
            SavesActionNoticeText.Opacity = 1;
            return;
        }
        AnimatePair(SavesActionNoticeText, SavesActionNoticeMotion, 0, 1, 5, 0, 0, 190);
    }

    private static void ConfigureResponsiveRow(RepositoryRow row, double width)
    {
        var narrow = width < 315;
        Grid.SetRow(row.Actions, narrow ? 1 : 0);
        Grid.SetColumn(row.Actions, narrow ? 1 : 2);
        Grid.SetColumnSpan(row.Actions, narrow ? 2 : 1);
        row.Actions.HorizontalAlignment = narrow ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        Grid.SetColumnSpan(row.Main, narrow ? 2 : 1);
    }

    private void StartMemoryDemo(RepositoryRow row)
    {
        _demoTimer.Stop();
        _demoRunning = false;
        ResetDemoRow();
        _demoRow = row;
        _demoProgress = 0;
        _demoRunning = true;
        DemoProgressCard.Visibility = Visibility.Visible;
        DemoProgressCard.Opacity = 0;
        DemoProgressMotion.Y = 7;
        DemoCancelButton.Visibility = Visibility.Visible;
        DemoCancelButton.IsEnabled = true;
        row.DemoStatus.Visibility = Visibility.Visible;
        row.DemoBar.Visibility = Visibility.Visible;
        row.DemoStatus.Text = string.Format(Get("repositoryDemoRowProgressFormat"), 0);
        row.DemoBar.Value = 0;
        UpdateDemoProgressText();
        if (!_reduceMotion)
            AnimatePair(DemoProgressCard, DemoProgressMotion, 0, 1, 7, 0, 0, 230);
        else
        {
            DemoProgressCard.Opacity = 1;
            DemoProgressMotion.Y = 0;
        }
        _demoTimer.Start();
    }

    private void ResetDemoRow()
    {
        if (_demoRow is null)
            return;

        _demoRow.DemoStatus.Visibility = Visibility.Collapsed;
        _demoRow.DemoStatus.Opacity = 1;
        _demoRow.DemoStatus.Text = string.Empty;
        _demoRow.DemoBar.Visibility = Visibility.Collapsed;
        _demoRow.DemoBar.Opacity = 1;
        _demoRow.DemoBar.Value = 0;
        _demoRow = null;
    }

    private void DemoTimer_Tick(object? sender, object args)
    {
        if (!_demoRunning || _demoRow is null)
            return;
        _demoProgress = Math.Min(100, _demoProgress + 1.6);
        _demoRow.DemoBar.Value = _demoProgress;
        UpdateDemoRowText();
        UpdateDemoProgressText();
        if (_demoProgress < 100)
            return;

        _demoTimer.Stop();
        _demoRunning = false;
        HideDemoCancelButtonAndRestoreFocus();
        _demoRow.DemoStatus.Text = Get("repositoryDemoStepComplete");
        DemoProgressStep.Text = Get("repositoryDemoStepComplete");
    }

    private void DemoCancelButton_Click(object sender, RoutedEventArgs args)
    {
        if (!_demoRunning)
            return;
        _demoTimer.Stop();
        _demoRunning = false;
        HideDemoCancelButtonAndRestoreFocus();
        if (_demoRow is not null)
            _demoRow.DemoStatus.Text = Get("repositoryDemoStepStopped");
        DemoProgressStep.Text = Get("repositoryDemoStepStopped");
    }

    private void HideDemoCancelButtonAndRestoreFocus()
    {
        bool restoreFocus = DemoCancelButton.FocusState != FocusState.Unfocused;
        DemoCancelButton.Visibility = Visibility.Collapsed;
        if (restoreFocus && _demoRow is not null)
            _demoRow.InstallButton.Focus(FocusState.Programmatic);
    }

    private void UpdateDemoRowText()
    {
        if (_demoRow is null)
            return;
        _demoRow.DemoStatus.Text = _demoRunning
            ? string.Format(Get("repositoryDemoRowProgressFormat"), (int)_demoProgress)
            : Get(_demoProgress >= 100 ? "repositoryDemoStepComplete" : "repositoryDemoStepStopped");
    }

    private void UpdateDemoProgressText()
    {
        if (DemoProgressCard.Visibility == Visibility.Collapsed)
            return;
        DemoProgressPercent.Text = $"{(int)_demoProgress}%";
        DemoProgressBar.Value = _demoProgress;
        DemoProgressStep.Text = Get(DemoStepKey());
        AutomationProperties.SetName(DemoProgressBar,
            string.Format(Get("repositoryDemoProgressAutomationFormat"), (int)_demoProgress));
    }

    private string DemoStepKey() => !_demoRunning
        ? _demoProgress >= 100 ? "repositoryDemoStepComplete" : "repositoryDemoStepStopped"
        : _demoProgress < 12 ? "repositoryDemoStepPreparing"
        : _demoProgress < 64 ? "repositoryDemoStepDownloading"
        : "repositoryDemoStepInstalling";

    private void ShowActionNotice(string key)
    {
        _actionNoticeKey = key;
        ActionNoticeText.Text = Get(key);
        _noticeTimer.Stop();
        _noticeStoryboard?.Stop();
        ActionNotice.Visibility = Visibility.Visible;
        if (_reduceMotion)
        {
            ActionNotice.Opacity = 1;
            ActionNoticeMotion.Y = 0;
        }
        else
        {
            ActionNotice.Opacity = 0;
            ActionNoticeMotion.Y = 5;
            AnimatePair(ActionNotice, ActionNoticeMotion, 0, 1, 5, 0, 0, 190);
        }
        _noticeTimer.Start();
    }

    private void NoticeTimer_Tick(object? sender, object args)
    {
        _noticeTimer.Stop();
        if (_reduceMotion)
        {
            ActionNotice.Visibility = Visibility.Collapsed;
            _actionNoticeKey = null;
            return;
        }

        _noticeStoryboard?.Stop();
        var storyboard = new Storyboard();
        AddAnimation(storyboard, ActionNotice, "Opacity", 1, 0, 0, 150, 0);
        AddAnimation(storyboard, ActionNoticeMotion, "Y", 0, -4, 0, 170, 0);
        storyboard.Completed += (_, _) =>
        {
            ActionNotice.Visibility = Visibility.Collapsed;
            ActionNotice.Opacity = 1;
            ActionNoticeMotion.Y = 0;
            _actionNoticeKey = null;
        };
        _noticeStoryboard = storyboard;
        storyboard.Begin();
    }

    private void Pane_Loaded(object sender, RoutedEventArgs args)
    {
        if (!_hasSelectedSection)
            ShowSection(false, _reduceMotion);
        else if (_demoRunning)
            _demoTimer.Start();
    }

    private void Pane_Unloaded(object sender, RoutedEventArgs args)
    {
        _demoTimer.Stop();
        _noticeTimer.Stop();
    }

    private static void SetFocusBrushes(Control control, Brush primary, Brush secondary)
    {
        control.FocusVisualPrimaryBrush = primary;
        control.FocusVisualSecondaryBrush = secondary;
    }

    private void AnimatePair(FrameworkElement element, TranslateTransform translation,
        double fromOpacity, double toOpacity, double fromY, double toY, int delay, int duration)
    {
        var storyboard = new Storyboard();
        AddAnimation(storyboard, element, "Opacity", fromOpacity, toOpacity, 0, duration, delay);
        AddAnimation(storyboard, translation, "Y", fromY, toY, 0, duration + 35, delay);
        if (ReferenceEquals(element, ActionNotice))
            _noticeStoryboard = storyboard;
        storyboard.Begin();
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

    private string Get(string key)
    {
        var localized = _text(key);
        return string.IsNullOrWhiteSpace(localized) || localized == key ? FallbackText(key) : localized;
    }

    private static string FallbackText(string key) => key switch
    {
        "repositoryHeading" => "游戏仓库",
        "repositoryDescription" => "查看候选仓库与当前已加载的本地仓库。",
        "repositoryDemoBannerTitle" => "仅界面演示",
        "repositoryDemoBannerBody" => "候选项与操作状态均为预览；不会联网、下载或更改文件。",
        "repositoryLocalHeading" => "本地仓库",
        "repositoryLocalCount" => "0 个已加载",
        "repositoryLocalEmptyTitle" => "本地仓库列表为空",
        "repositoryLocalEmptyBody" => "页面未扫描磁盘；0 项仅表示当前未加载任何仓库。",
        "repositoryCandidatesHeading" => "支持仓库",
        "repositoryCandidatesDescription" => "候选仓库状态尚未连接；更新按钮仅为样式预览，不代表存在更新。",
        "repositoryStatusUnknown" => "候选仓库 · 状态未知",
        "repositoryInstallTooltip" => "运行内存演示流程，不下载任何内容",
        "repositoryInstallActionFormat" => "演示安装 {0}（仅内存，不下载）",
        "repositoryLocalActionsPreviewTitle" => "本地操作演示",
        "repositoryLocalActionsPreviewBody" => "此示例不计入本地仓库列表。",
        "repositoryLocalActionsPreviewTooltip" => "打开本地仓库操作菜单预览",
        "repositoryUpdatePreviewAction" => "演示更新",
        "savesBrowsePreviewAction" => "选择存档目录",
        "savesBrowsePreviewUnavailable" => "尚未接入，不会浏览或更改本地文件。",
        "repositoryMoveUpAction" => "上移",
        "repositoryMoveDownAction" => "下移",
        "repositoryUninstallAction" => "卸载",
        "repositoryUpdatePreviewTooltip" => "更新样式预览；未检测更新",
        "repositoryActionUnavailable" => "未接入，不会执行下载或更改文件。",
        "repositoryDemoProgressTitle" => "模拟下载与安装进度",
        "repositoryDemoCancel" => "停止演示",
        "repositoryDemoProgressAutomationFormat" => "总进度 {0}%，仅内存演示",
        "repositoryDemoRowProgressFormat" => "演示进度 {0}% · 不会写入文件",
        "repositoryDemoStepPreparing" => "演示步骤：准备任务（不会写入目录）",
        "repositoryDemoStepDownloading" => "演示步骤：下载阶段（不会访问网络）",
        "repositoryDemoStepInstalling" => "演示步骤：安装阶段（不会写入文件）",
        "repositoryDemoStepComplete" => "演示完成，未安装任何仓库。",
        "repositoryDemoStepStopped" => "演示已停止，未安装任何仓库。",
        "savesHeading" => "存档管理",
        "savesDescription" => "管理游戏存档的界面预览。",
        "savesUnavailableTitle" => "存档状态未接入",
        "savesUnavailableBody" => "没有服务端状态，本页不会扫描、读取、备份或修改本地存档。",
        "savesEmptyTitle" => "暂无可显示的存档",
        "savesEmptyBody" => "当前没有接入存档数据源，因此不能判断本地存档是否存在。",
        _ => key
    };

    private sealed class RepositoryRow
    {
        public RepositoryRow(string name, bool showUpdatePreview)
        {
            Name = name;
            Card = new Border
            {
                Padding = new Thickness(11, 9, 9, 9),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6)
            };
            RootGrid = new Grid { ColumnSpacing = 10, RowSpacing = 4 };
            RootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(23) });
            RootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            RootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            RootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Card.Child = RootGrid;

            RepositoryIcon = new FontIcon
            {
                Glyph = "\uE8B7",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 16,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 0)
            };
            Grid.SetRowSpan(RepositoryIcon, 2);
            RootGrid.Children.Add(RepositoryIcon);

            Main = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(Main, 1);
            RootGrid.Children.Add(Main);
            NameText = new TextBlock
            {
                Text = name,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            Main.Children.Add(NameText);
            Status = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap };
            Main.Children.Add(Status);
            DemoStatus = new TextBlock { FontSize = 10, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            Main.Children.Add(DemoStatus);
            DemoBar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Height = 4, Visibility = Visibility.Collapsed };
            Main.Children.Add(DemoBar);

            Actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(Actions, 2);
            RootGrid.Children.Add(Actions);

            if (showUpdatePreview)
            {
                UpdateButton = new Button
                {
                    MinWidth = 52,
                    Height = 32,
                    Padding = new Thickness(7, 3, 7, 3),
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(5)
                };
                Actions.Children.Add(UpdateButton);
            }

            InstallButton = new Button
            {
                Width = 34,
                Height = 34,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(5)
            };
            InstallIcon = new FontIcon
            {
                Glyph = "\uE896",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 14
            };
            InstallButton.Content = InstallIcon;
            Actions.Children.Add(InstallButton);


        }

        public string Name { get; }
        public Border Card { get; }
        public Grid RootGrid { get; }
        public StackPanel Main { get; }
        public StackPanel Actions { get; }
        public FontIcon RepositoryIcon { get; }
        public TextBlock NameText { get; }
        public TextBlock Status { get; }
        public TextBlock DemoStatus { get; }
        public ProgressBar DemoBar { get; }
        public Button? UpdateButton { get; }
        public Button InstallButton { get; }
        public FontIcon InstallIcon { get; }
    }
}
