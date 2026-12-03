using System.Globalization;
using System.IO;
using LauncherVI.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace LauncherVI;

/// <summary>
/// Precompile settings：运行端口自带的着色器 / 管线预热，并查看它启动的任务。
/// 缓存位置与清理策略已经合并到「目录」页，这里只显示缓存路径，避免两处各配一份。
/// </summary>
public sealed partial class PrecompilePane : UserControl
{
    private Storyboard? _entranceStoryboard;

    private static readonly (string Key, string Value)[] Modes = LauncherOptionSets.PrecompileModes;

    private Func<string, string> _loc = key => key;
    private bool _loading = true;
    private LauncherJob? _job;
    private CancellationTokenSource? _cancellation;

    public PrecompilePane()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
    }

    internal void ApplyLocalization(LauncherText text)
    {
        _loc = text.Get;
        ModeTitle.Text = _loc("precompileModeTitle");
        ModeHint.Text = _loc("precompileModeHint");
        ModeLabel.Text = _loc("precompileModeLabel");
        JobsLabel.Text = _loc("precompileJobsLabel");
        RunTitle.Text = _loc("precompileRunTitle");
        RunHint.Text = _loc("precompileRunHint");
        RunButton.Content = _loc("precompileRun");
        ArgsTitle.Text = _loc("precompileArgsTitle");
        ArgsHint.Text = _loc("precompileArgsHint");
        FillSelectors();
        Refresh();
    }

    private void FillSelectors()
    {
        _loading = true;
        ModeSelector.Items.Clear();
        foreach (var (key, value) in Modes)
            ModeSelector.Items.Add(new ComboBoxItem { Content = _loc(key), Tag = value });
        _loading = false;
    }

    internal void ApplyPalette(Brush surface, Brush line, Brush text, Brush muted, Brush accent, Brush accentSoft)
    {
        ((SolidColorBrush)Resources["PaneCardBrush"]).Color = ((SolidColorBrush)surface).Color;
        ((SolidColorBrush)Resources["PaneLineBrush"]).Color = ((SolidColorBrush)line).Color;
        ((SolidColorBrush)Resources["PaneTextBrush"]).Color = ((SolidColorBrush)text).Color;
        ((SolidColorBrush)Resources["PaneMutedBrush"]).Color = ((SolidColorBrush)muted).Color;
        ((SolidColorBrush)Resources["PaneAccentBrush"]).Color = ((SolidColorBrush)accent).Color;
        ((SolidColorBrush)Resources["PaneAccentSoftBrush"]).Color = ((SolidColorBrush)accentSoft).Color;
    }

    internal Control[] FocusStops()
    {
        Control[] stops = [OnLaunchToggle, ModeSelector, JobsBox, RunButton, ArgsBox];
        return stops.Where(control => control.IsEnabled && control.Visibility == Visibility.Visible).ToArray();
    }

    internal void Refresh()
    {
        var settings = LauncherRuntime.Settings;
        var precompile = settings.Precompile;
        _loading = true;
        OnLaunchToggle.IsOn = precompile.OnLaunch;
        SelectByValue(ModeSelector, precompile.Mode);
        JobsBox.Value = precompile.Jobs;
        ArgsBox.Text = string.Join(Environment.NewLine, precompile.ExtraArgs);
        _loading = false;
        CacheLocationHint.Text = $"{_loc("gameDirShaderLabel")} · {LauncherPrecompile.ResolveCacheDir(settings)}";
        UpdateSupport();
    }

    private static void SelectByValue(ComboBox selector, string value)
    {
        for (int index = 0; index < selector.Items.Count; index += 1)
        {
            if (selector.Items[index] is ComboBoxItem item && item.Tag is string tag
                && string.Equals(tag, value, StringComparison.OrdinalIgnoreCase))
            {
                selector.SelectedIndex = index;
                return;
            }
        }
        selector.SelectedIndex = 0;
    }

    private void UpdateSupport()
    {
        var settings = LauncherRuntime.Settings;
        string repo = settings.Ui.SelectedRepo;
        var adapter = LauncherRuntime.AdapterFor(repo);
        if (adapter is null)
        {
            SupportStatus.Text = _loc("precompileNoRepo");
            RunButton.IsEnabled = false;
            return;
        }

        var (supported, reason) = LauncherPrecompile.Support(adapter);
        SupportStatus.Text = supported ? string.Format(_loc("precompileSupported"), repo) : reason;
        bool installed = LauncherRuntime.InstalledFor(repo) is not null;
        RunButton.IsEnabled = supported && installed && _job is null;
    }

    private void OnLaunch_Toggled(object sender, RoutedEventArgs args)
    {
        if (_loading)
            return;
        LauncherRuntime.Settings.Precompile.OnLaunch = OnLaunchToggle.IsOn;
        LauncherRuntime.Save();
    }

    private void Mode_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (_loading)
            return;
        if (ModeSelector.SelectedItem is ComboBoxItem { Tag: string tag })
            LauncherRuntime.Settings.Precompile.Mode = tag;
        LauncherRuntime.Save();
    }

    private void Jobs_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || double.IsNaN(args.NewValue))
            return;
        LauncherRuntime.Settings.Precompile.Jobs = (int)Math.Clamp(args.NewValue, 0, 128);
        LauncherRuntime.Save();
    }

    private void Args_LostFocus(object sender, RoutedEventArgs args)
    {
        if (_loading)
            return;
        LauncherRuntime.Settings.Precompile.ExtraArgs = (ArgsBox.Text ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        LauncherRuntime.Save();
    }

    private async void Run_Click(object sender, RoutedEventArgs args)
    {
        if (_job is not null)
            return;

        var settings = LauncherRuntime.Settings;
        string repo = settings.Ui.SelectedRepo;
        var adapter = LauncherRuntime.AdapterFor(repo);
        var installed = LauncherRuntime.InstalledFor(repo);
        if (adapter is null || installed is null)
            return;

        _cancellation = new CancellationTokenSource();
        _job = LauncherRuntime.Jobs.Start("precompile", repo);
        RunButton.IsEnabled = false;
        RunProgress.Visibility = Visibility.Visible;
        RunProgress.Value = 0;
        RunStatus.Text = _loc("precompileRunning");

        var job = _job;
        job.Changed += changed => DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(_job, changed))
                return;
            var progress = changed.Snapshot().Progress;
            RunProgress.Value = Math.Clamp(progress.Percent, 0, 100);
            string detail = progress.Detail.Length > 0 ? progress.Detail : progress.Phase;
            RunStatus.Text = detail.Length > 0 ? $"{progress.Percent}% · {detail}" : _loc("precompileRunning");
        });

        bool completed = false;
        try
        {
            var (ok, error, cacheDir) = await LauncherPrecompile.RunAsync(job, adapter, settings, installed,
                LauncherRuntime.GameExePath(), _cancellation.Token).ConfigureAwait(true);
            completed = ok;
            if (ReferenceEquals(_job, job))
            {
                RunStatus.Text = ok ? string.Format(_loc("precompileDone"), cacheDir) : error;
                RunProgress.Value = ok ? 100 : 0;
            }
            if (ok)
            {
                settings.Stats.LastPrecompileAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                LauncherRuntime.Save();
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_job, job))
                RunStatus.Text = _loc("precompileCancelled");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (ReferenceEquals(_job, job))
                RunStatus.Text = error.Message;
        }
        finally
        {
            if (ReferenceEquals(_job, job))
            {
                // 取消路径下 Cancel() 已把状态置为 Cancelled，Finish() 会静默返回；
                // 这里按真实结果收尾，避免任务状态与界面提示不一致。
                job.Finish(completed ? LauncherJobState.Done : LauncherJobState.Failed);
                _job = null;
                _cancellation?.Dispose();
                _cancellation = null;
                RunProgress.Visibility = Visibility.Collapsed;
                UpdateSupport();
            }
        }
    }

    internal void CancelPendingRun() => _cancellation?.Cancel();

    internal void AnimateEntrance(bool reduceMotion)
    {
        _entranceStoryboard?.Stop();
        _entranceStoryboard = null;
        if (reduceMotion)
        {
            PaneBody.Opacity = 1;
            PaneMotion.Y = 0;
            return;
        }

        PaneBody.Opacity = 0;
        PaneMotion.Y = 8;
        var storyboard = new Storyboard();
        var fade = new DoubleAnimation
        {
            To = 1,
            Duration = TimeSpan.FromMilliseconds(230),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(fade, PaneBody);
        Storyboard.SetTargetProperty(fade, "Opacity");
        storyboard.Children.Add(fade);
        var move = new DoubleAnimation
        {
            To = 0,
            Duration = TimeSpan.FromMilliseconds(290),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(move, PaneMotion);
        Storyboard.SetTargetProperty(move, "Y");
        storyboard.Children.Add(move);
        _entranceStoryboard = storyboard;
        storyboard.Begin();
    }
}
