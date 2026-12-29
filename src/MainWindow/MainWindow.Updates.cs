using System.Globalization;
using Microsoft.UI.Xaml.Media;
using LauncherVI.Engine;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using LauncherVI.Updates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LauncherVI;

public sealed partial class MainWindow
{
    private UpdateFeedClient? _updateFeed;
    private UpdateRelease? _availableUpdate;
    private volatile VerifiedUpdatePackage? _verifiedUpdatePackage;
    private UpdateHelperLauncher.PreparedUpdate? _preparedUpdate;
    private readonly UpdateOperation _preparingUpdate = new();
    private bool _updateHandoffInProgress;
    private bool _resumeSilentUpdate;
    private bool _closingForExplicitUpdate;
    private readonly UpdateOperation _backgroundDownload = new();
    // 上一次检查拿到的 release 日志（markdown 原文）：弹窗和设置页共用，不重复抓取。
    private string? _availableUpdateNotes;
    private bool _availableUpdateNotesFailed;
    private IReadOnlyList<UpdateFeedProbeResult>? _lastUpdateProbeResults;
    private string? _activeUpdateSourceLabel;
    private UpdateUiSnapshot _lastUpdateSnapshot = new(UpdateUiActivity.Idle);
    private readonly UpdateOperation _updateOperation = new();
    private bool _updateDialogOpen;
    private bool _updateBlockedByRollback;

    private void InitializeUpdateSupport()
    {
#if DEBUG
        // 只有 Debug 构建才有这个演示入口（见 MainWindow.UpdateDemo.cs）。
        _ = RunUpdateDialogDemoIfRequestedAsync();
#endif
        try
        {
            if (!UpdateTrustConfiguration.Compiled.IsConfigured)
            {
                LauncherLog.Write("update", "内置更新信任材料为空（IsConfigured=false），更新页按「未配置」处理");
                PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.NotConfigured));
                return;
            }

            UpdateTrustConfiguration trust = UpdateTrustConfiguration.Compiled;
            _ = _modules.RunAsync("update.cleanup", () => UpdateMaintenance.ReclaimAsync(() => _verifiedUpdatePackage?.FilePath, _modules.Token));
            LauncherLog.Write("update", $"更新信任材料已载入：channel={trust.Channel} feeds={trust.FeedUris.Count} [{string.Join(", ", trust.FeedUris.Select(uri => uri.Host))}]");
            _updateFeed = new UpdateFeedClient();
            PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Idle, SourceConfigured: true));
            GameSettingsSession.Changed += OnUpdateGameStateChanged;
            _ = _modules.RunAsync("startup-update", () => _startupUpdate.RunAsync(
                TimeSpan.FromSeconds(8), _modules.Token, LoadStagedUpdateOnStartupAsync, ReadUpdateState,
                interactive => CheckForUpdatesAsync(interactive), ResumeSilentUpdate, () => _resumeSilentUpdate = true));
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or CryptographicException)
        {
            LauncherLog.Write("update", $"更新信任材料载入失败：{error.Message}");
            PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Failed));
        }
    }

    private string EffectiveUpdateMode() => _settingsSession.Current.Updates.EffectiveMode();

    private async Task<bool> LoadStagedUpdateOnStartupAsync()
    {
        var verified = await _staging.LoadAsync(_modules.Token);
        if (_closed || verified is null) return false;
        var release = verified.Release;
        _availableUpdate = release;
        _verifiedUpdatePackage = verified;
        _activeUpdateSourceLabel = UpdateFeedClient.FormatSourceLabel(release.FeedUri);
        _updateBlockedByRollback = false;

        PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.ReadyToInstall, release.Version,
            CanInstall: true, SourceConfigured: true));
        return true;
    }

    private void ClearStagedUpdate()
    {
        InvalidatePreparedUpdate();
        string? pkg = _verifiedUpdatePackage?.FilePath;
        _verifiedUpdatePackage = null;
        if (pkg is null) return;
        string? staging = _staging.ExistingDirectory();
        if (staging is not null)
            StagedUpdateStore.Clear(staging, pkg);
    }

    private void CancelBackgroundDownload() => _backgroundDownload.Stop();

    private bool GameOrLaunchActive =>
        _launchInFlight || GameSettingsSession.IsRunning || LauncherProcess.IsRunningNoPump(_gameProcess);

    private void OnUpdateGameStateChanged()
    {
        if (_closed) return;
        if (GameSettingsSession.IsRunning)
        {
            if (_backgroundDownload.Busy || _preparingUpdate.Busy)
            {
                _resumeSilentUpdate = true;
                _backgroundDownload.CancelAutomatic();
                _preparingUpdate.CancelAutomatic();
            }
        }
        else if (_resumeSilentUpdate)
            DispatcherQueue.TryEnqueue(ResumeSilentUpdate);
    }

    private void InvalidatePreparedUpdate()
    {
        _preparingUpdate.Stop();
        _startupUpdate.Wake();
        _preparedUpdate?.Dispose();
        _preparedUpdate = null;
    }

    private async Task PrepareSilentUpdateAsync(VerifiedUpdatePackage package)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_modules.Token);
        if (!_preparingUpdate.TryBegin(cts, automatic: true)) return;
        UpdateHelperLauncher.PreparedUpdate? prepared = null;
        try
        {
            _staging.EnsureUpdateDataOutsideInstallation();
            var token = cts.Token;
            prepared = await Task.Run(() => UpdateHelperLauncher.PrepareAsync(package.Release, package.FilePath,
                LauncherBuildInfo.Version, token, relaunchAfterUpdate: false), token).ConfigureAwait(true);
            if (_closed || cts.IsCancellationRequested || !_preparingUpdate.Owns(cts)
                || !ReferenceEquals(_verifiedUpdatePackage, package) || _availableUpdate is not { } release
                || !package.Matches(release) || !EligibleForSilentUpdate(release))
                return;
            _preparedUpdate = prepared;
            prepared = null;
            if (_lastUpdateSnapshot.Activity == UpdateUiActivity.Available)
                PublishUpdateState(_lastUpdateSnapshot);
            LauncherLog.Write("update", $"更新 {release.Version} 已完成交接准备，正常退出后应用。");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (UpdatePackageChangedException error)
        {
            if (!_closed && ReferenceEquals(_verifiedUpdatePackage, package))
                ClearStagedUpdate();
            LauncherLog.Warn("update", $"暂存包校验失败，下次检查将重新下载：{error.Message}");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException
            or UnauthorizedAccessException or SecurityException or Win32Exception or CryptographicException or ArgumentException)
        {
            LauncherLog.Warn("update", $"暂未完成更新交接准备，保留已下载的包：{error.Message}");
        }
        finally
        {
            prepared?.Dispose();
            if (_preparingUpdate.End(cts))
            {
                _startupUpdate.Wake();
                if (!_closed && _resumeSilentUpdate && !GameOrLaunchActive) ResumeSilentUpdate();
            }
        }
    }

    private void TryLaunchStagedUpdateOnExit()
    {
        if (!_exitRequested || _closingForExplicitUpdate || _updateHandoffInProgress || _backgroundDownload.Busy
            || Environment.HasShutdownStarted || App.HasUnhandledCrashOccurred || _updateOperation.Busy
            || _preparedUpdate is not { } prepared || _availableUpdate is not { } release
            || _verifiedUpdatePackage is not { } package || !EligibleForSilentUpdate(release)
            || !package.Matches(release) || GameOrLaunchActive)
            return;

        using var operation = _portOperation.TryEnter();
        if (operation is null) return;
        try
        {
            string? installDir = UpdateWatchdog.TryGetCurrentInstallDirectory();
            if (!StagedUpdateStore.CanApplyNow(installDir, LauncherBuildInfo.Version, release.Version))
                return;
            _staging.EnsureUpdateDataOutsideInstallation();
            using var helper = prepared.Start();
            // Keep the independently verified download. Startup removes it after a successful
            // version change, or uses it to prepare another normal exit after a failed handoff.
            LauncherLog.Write("update", $"退出时已交接静默更新 {release.Version}，不会重新打开启动器。");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException
            or UnauthorizedAccessException or SecurityException or Win32Exception or ArgumentException)
        {
            LauncherLog.Warn("update", $"退出时未能交接更新，暂存包已保留：{error.Message}");
        }
    }

    private void StartPendingUpdatePromotionWatchdog(bool healthProbeActive) =>
        _ = _modules.RunAsync("update.promotion", async () =>
        {
            if (!await Task.Run(() => UpdateMaintenance.PromoteAsync(healthProbeActive,
                () => App.HasUnhandledCrashOccurred, _modules.Token), _modules.Token)) return;
            _modules.TryRun("plugins.cleanup", () => _pluginHost?.CleanupLegacyDanmaku());
            if (_verifiedUpdatePackage is not null) _modules.TryRun("update.resume", ResumeSilentUpdate);
        });

    private async void UpdateCheckRequested(object? sender, EventArgs args) =>
        await CheckForUpdatesAsync(interactive: true).ConfigureAwait(true);

    private void UpdateModeChanged(object? sender, string mode)
    {
        string normalized = UpdateSettings.NormalizeMode(mode);
        if (!UpdatePreferenceSaved(_updateWrites.SetMode(normalized))) return;
        LauncherLog.Write("update", $"更新方式已切换为：{normalized}");

        if (normalized == UpdateSettings.ModeManual)
        {
            _updateOperation.CancelAutomatic();
            _updateNotesRequest.Stop();
        }
        if (normalized != UpdateSettings.ModeSilent)
        {
            _resumeSilentUpdate = normalized != UpdateSettings.ModeManual && _startupUpdate.Waiting && GameOrLaunchActive;
            InvalidatePreparedUpdate();
            CancelBackgroundDownload();
            if (_lastUpdateSnapshot.Activity == UpdateUiActivity.Downloading && _lastUpdateSnapshot.BackgroundDownload && _availableUpdate is not null)
            {
                PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Available, _availableUpdate.Version,
                    CanInstall: true, SourceConfigured: UpdateTrustConfiguration.Compiled.IsConfigured));
                return;
            }
        }
        else
        {
            ResumeSilentUpdate();
        }

        PublishUpdateState(_lastUpdateSnapshot);
    }

    private bool UpdatePreferenceSaved(bool saved)
    {
        if (!saved)
        {
            PublishUpdateState(_lastUpdateSnapshot);
            ShowLauncherNotice("launcher.preference", _text.Get("updates"), _text.Get("updatePreferenceSaveFailed"));
        }
        return saved;
    }

    private void UpdateSourcePreferenceChanged(object? sender, (bool AutoProbe, string PreferredSource) pref)
    {
        if (!UpdatePreferenceSaved(_updateWrites.SetSource(pref.AutoProbe, pref.PreferredSource ?? string.Empty))) return;
        var updates = _settingsSession.Current.Updates;
        LauncherLog.Write("update", pref.AutoProbe
            ? "更新源设置：已开启自动测速选源"
            : $"更新源设置：已关闭自动测速，优先使用 {(string.IsNullOrEmpty(updates.PreferredSource) ? "默认顺序 (R2)" : updates.PreferredSource)}");
        PublishUpdateState(_lastUpdateSnapshot);
    }

    // Both manual and silent updates use the same verified package transfer. Only the
    // silent path can be cancelled outside the explicit install confirmation dialog.
    private async Task<string> TrackPackageDownloadAsync(UpdateFeedClient feed, UpdateRelease release,
        string staging, CancellationToken token, Action<long, long> progress, bool background)
    {
        using var task = _updateCoordinator.Track("launcher", _text.Get("taskCenterLauncher"),
            release.Version, canCancel: background);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, task.Token);
        try
        {
            string package = await feed.DownloadVerifiedAsync(release, staging, linked.Token, (received, total) =>
            {
                task.ReportBytes(received, total, restart: received == 0);
                progress(received, total);
            });
            task.Complete(true, _text.Get("taskCenterVerified"));
            return package;
        }
        catch (OperationCanceledException)
        {
            task.Cancelled(_text.Get("consoleStateCancelled"));
            throw;
        }
    }

    private async Task StartBackgroundDownloadAsync(UpdateRelease release)
    {
        if (_closed || _exitRequested || _backgroundDownload.Busy || _updateOperation.Busy || LauncherOnlineStatus.ManualOffline
            || !ReferenceEquals(_availableUpdate, release) || !EligibleForSilentUpdate(release) || GameOrLaunchActive)
            return;

        CancelBackgroundDownload();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_modules.Token);
        if (!_backgroundDownload.TryBegin(cts, automatic: true)) return;
        try
        {
            PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Downloading, release.Version, 0,
                IsWorking: true, CanInstall: false, SourceConfigured: true, BackgroundDownload: true));
            EnsureUpdateRuntimeMatches(release);
            using var feed = CreateUpdateOperationClient();
            string staging = _staging.UpdateStagingDirectory();
            string package;
            int lastWhole = -1;
            using (var online = new OnlineOperation(OnlineFeature.Updates, cts.Token))
            {
                package = await TrackPackageDownloadAsync(feed, release, staging, cts.Token, (received, total) =>
                {
                    if (_closed || cts.IsCancellationRequested || total <= 0)
                        return;
                    int whole = (int)Math.Clamp(received * 100d / total, 0, 100);
                    if (whole == lastWhole)
                        return;
                    lastWhole = whole;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_closed && !cts.IsCancellationRequested && _backgroundDownload.Owns(cts))
                        {
                            PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Downloading, release.Version, whole,
                                IsWorking: true, CanInstall: false, SourceConfigured: true, BackgroundDownload: true));
                        }
                    });
                }, background: true);
                online.Complete(true);
            }

            if (_closed || cts.IsCancellationRequested || !_backgroundDownload.Owns(cts)
                || !ReferenceEquals(_availableUpdate, release) || !EligibleForSilentUpdate(release))
            {
                UpdatePackageCleanup.Release(staging, package);
                return;
            }

            try { StagedUpdateStore.Save(staging, release, package); }
            catch
            {
                UpdatePackageCleanup.Release(staging, package);
                throw;
            }
            _verifiedUpdatePackage = new(release, package);
            if (feed.LastDownloadFeedUri is { } dlFeed)
            {
                _activeUpdateSourceLabel = UpdateFeedClient.FormatSourceLabel(dlFeed);
                LauncherLog.Write("update", $"后台静默更新包已就绪：{release.Version}（来源 {_activeUpdateSourceLabel} / {dlFeed.Host}），正在准备退出时交接");
            }
            else
            {
                LauncherLog.Write("update", $"后台静默更新包已就绪：{release.Version}，正在准备退出时交接");
            }
            PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.ReadyToInstall, release.Version,
                CanInstall: true, SourceConfigured: true));
        }
        catch (OperationCanceledException)
        {
            if (!_closed && _backgroundDownload.Owns(cts) && _availableUpdate is not null)
            {
                PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Available, _availableUpdate.Version,
                    CanInstall: true, SourceConfigured: true));
            }
        }
        catch (Exception error) when (error is UpdateRuntimeChangedException or HttpRequestException or IOException
            or InvalidOperationException or InvalidDataException or CryptographicException or JsonException
            or ArgumentException or UnauthorizedAccessException or SecurityException)
        {
            LauncherLog.Write("update", $"后台静默下载失败（回落为手动提示）：{error.Message}");
            if (!_closed && _backgroundDownload.Owns(cts) && _availableUpdate is not null)
            {
                PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Available, _availableUpdate.Version,
                    CanInstall: true, SourceConfigured: true));
            }
        }
        finally
        {
            if (_backgroundDownload.End(cts))
            {
                if (!_closed && (_resumeSilentUpdate || _verifiedUpdatePackage?.Matches(release) == true))
                    ResumeSilentUpdate();
            }
        }
    }

    /// <summary>
    /// 发现新版本时的弹窗：大标题「更新」，第二行「当前版本 → 新版本」，
    /// 第三行只读富文本（Markdown 渲染，可滚动翻页），下面是
    /// 「立即安装 / 稍后 / 该版本不再提醒」。只有「该版本不再提醒」会写 SkippedTag。
    /// 点「立即安装」后弹窗不关闭：正文盖一层进度遮罩，主按钮变成「(33%) 正在下载」，
    /// 右侧只剩一个小的「取消」；取消后停止下载并恢复三个按钮。
    /// </summary>
    private async Task ShowUpdateDialogAsync(string version, CancellationTokenSource action,
        string? notesOverride = null, bool notesFailedOverride = false)
    {
        if (_closed || _updateDialogOpen || Root.XamlRoot is not { } xamlRoot)
            return;

        string notes = notesOverride ?? string.Empty;
        bool notesFailed = notesFailedOverride;
        if (notesOverride is null && !notesFailed && !_updateNotesRequest.Busy && _availableUpdate is { } currentRelease)
        {
            UpdateNotesResult fetched = await FetchUpdateNotesAsync(version, currentRelease.FeedUri, action.Token).ConfigureAwait(true);
            notes = fetched.Notes ?? string.Empty;
            notesFailed = fetched.Failed;
        }
        if (string.IsNullOrWhiteSpace(notes))
            notes = _text.Get(notesFailed ? "updateDialogNotesFailed" : "updateDialogNotesUnavailable");
        if (_closed || action.IsCancellationRequested)
            return;

        var theme = LauncherDialogTheme.FromPalette(_palette,
            _appearance.WindowStyle == AppearanceWindowStyle.Windows11);

        var versionLine = new TextBlock
        {
            Text = string.Format(CultureInfo.CurrentCulture, _text.Get("updateDialogVersionsFormat"),
                LauncherBuildInfo.DisplayVersion, version),
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 8),
            Foreground = new SolidColorBrush(theme.Muted),
            TextWrapping = TextWrapping.Wrap,
        };

        ScrollViewer body = LauncherDialog.Scroll(
            LauncherDialog.Text(LauncherMarkdown.ToPlainText(notes), theme), maxHeight: 320);

        var progressText = new TextBlock
        {
            Text = string.Empty,
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = new SolidColorBrush(theme.Text),
        };
        var progressBar = new ProgressBar { Minimum = 0, Maximum = 100, IsIndeterminate = true, Width = 220 };
        var progressStack = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        progressStack.Children.Add(progressText);
        progressStack.Children.Add(progressBar);

        // 遮罩盖在日志正文上：半透明同色底 + 居中的进度，下载期间正文不再可读。
        var overlay = new Grid
        {
            Background = new SolidColorBrush(theme.Surface) { Opacity = 0.92 },
            Visibility = Visibility.Collapsed,
        };
        overlay.Children.Add(progressStack);

        var host = new Grid();
        host.Children.Add(body);
        host.Children.Add(overlay);

        var content = new StackPanel { Spacing = 4 };
        content.Children.Add(versionLine);
        content.Children.Add(host);

        bool isStagedReady = _availableUpdate is { } stagedCandidate
            && string.Equals(stagedCandidate.Version, version, StringComparison.OrdinalIgnoreCase)
            && ReadyForExit(stagedCandidate);
        var dialog = LauncherDialog.Create(xamlRoot, theme, _text.Get("updateDialogHeading"), content,
            primaryButtonText: _text.Get(isStagedReady ? "updateDialogRestartInstall" : "updateDialogInstall"),
            secondaryButtonText: _text.Get(isStagedReady ? "updateDialogApplyOnExit" : "updateDialogLater"),
            closeButtonText: _text.Get("updateDialogIgnore"),
            defaultButton: ContentDialogButton.Primary);
        // Esc / 「稍后」「忽略」「取消」都只是把这次更新提示推掉，算返回手势；
        // 「立即安装」是提交，不接音效。
        AttachDialogBackSound(dialog);

        CancellationTokenSource? download = null;
        bool installing = false;

        void ShowIdleState()
        {
            installing = false;
            overlay.Visibility = Visibility.Collapsed;
            progressBar.IsIndeterminate = true;
            progressText.Text = string.Empty;
            dialog.PrimaryButtonText = _text.Get("updateDialogInstall");
            dialog.SecondaryButtonText = _text.Get("updateDialogLater");
            dialog.CloseButtonText = _text.Get("updateDialogIgnore");
            dialog.IsPrimaryButtonEnabled = true;
            dialog.IsSecondaryButtonEnabled = true;
        }

        async Task StartDownloadAsync()
        {
            if (installing || _availableUpdate is not { } release)
                return;

            installing = true;
            download = CancellationTokenSource.CreateLinkedTokenSource(action.Token);
            overlay.Visibility = Visibility.Visible;
            progressBar.IsIndeterminate = true;
            progressText.Text = string.Format(CultureInfo.CurrentCulture,
                _text.Get("updateDialogDownloadingFormat"), 0);
            dialog.PrimaryButtonText = string.Format(CultureInfo.CurrentCulture,
                _text.Get("updateDialogDownloadingFormat"), 0);
            dialog.SecondaryButtonText = string.Empty;
            dialog.CloseButtonText = _text.Get("updateDialogCancel");
            dialog.IsPrimaryButtonEnabled = false;
            dialog.IsSecondaryButtonEnabled = false;

            void Report(double percent)
            {
                if (_closed || !installing)
                    return;
                int whole = (int)Math.Clamp(percent, 0, 100);
                if (!DispatcherQueue.HasThreadAccess)
                {
                    DispatcherQueue.TryEnqueue(() => Report(whole));
                    return;
                }
                string caption = string.Format(CultureInfo.CurrentCulture,
                    _text.Get("updateDialogDownloadingFormat"), whole);
                progressBar.IsIndeterminate = false;
                progressBar.Value = whole;
                progressText.Text = caption;
                dialog.PrimaryButtonText = caption;
            }

            try
            {
                bool launched = await DownloadAndStartUpdateAsync(release, download.Token,
                    (received, total) =>
                    {
                        if (total > 0)
                            Report(received * 100d / total);
                    }, () =>
                    {
                        progressText.Text = _text.Get("updateDialogStartingHelper");
                        if (UpdateWatchdog.TryGetCurrentInstallDirectory() is { } installDirForDialog)
                            UpdateWatchdog.TryClearRollbackState(installDirForDialog);
                    }).ConfigureAwait(true);
                if (!launched)
                    return;
                download.Dispose();
                download = null;
                _updateOperation.End(action);
                dialog.Hide();
                CloseForUpdate();
                return;
            }
            catch (UpdateRuntimeChangedException error)
            {
                // 自更新 zip 不带运行时：这次发版的运行时和本机装的不一样，只能走安装包。
                LauncherLog.Write("update", $"更新需要重新安装（本机 {error.Installed} / 清单 {error.Required}）");
                ShowLauncherNotice("launcher.reinstall", _text.Get("updates"), _text.Get("updateRequiresReinstall"));
            }
            catch (OperationCanceledException)
            {
                // 用户点了取消：回到三个按钮，弹窗不关。
            }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
                or InvalidDataException or System.Security.Cryptography.CryptographicException or JsonException
                or ArgumentException or UnauthorizedAccessException or SecurityException or Win32Exception)
            {
                LauncherLog.Write("update", $"更新下载失败：{error.Message}");
                ShowLauncherNotice("launcher.failure", _text.Get("updates"), UpdateFailureMessage(error));
            }
            finally
            {
                download?.Dispose();
                download = null;
                ShowIdleState();
            }
        }

        dialog.PrimaryButtonClick += async (sender, args) =>
        {
            if (!installing)
            {
                args.Cancel = true;
                await StartDownloadAsync();
            }
        };
        dialog.SecondaryButtonClick += (_, args) =>
        {
            if (installing)
                args.Cancel = true;
        };
        dialog.CloseButtonClick += (_, args) =>
        {
            if (installing)
            {
                args.Cancel = true;
                download?.Cancel();
                return;
            }
            if (!UpdatePreferenceSaved(_updateWrites.SkipVersion(version)))
            {
                args.Cancel = true;
                return;
            }
            CancelBackgroundDownload();
            ClearStagedUpdate();
        };

        _updateDialogOpen = true;
        ContentDialogResult result;
        try
        {
            result = await LauncherDialog.ShowSerializedAsync(dialog, "update");
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException
            or InvalidOperationException or UnauthorizedAccessException)
        {
            LauncherLog.Write("update", $"更新弹窗失败：{error.Message}");
            return;
        }
        finally
        {
            _updateDialogOpen = false;
            download?.Dispose();
            download = null;
            LaunchButton.Focus(FocusState.Keyboard);
        }

        if (result == ContentDialogResult.Primary)
            _settingsSession.Current.Updates.SkippedTag = string.Empty;
    }



    /// <summary>
    /// 自更新 zip 不带运行时：下载之前先确认这台的运行时就是清单假设的那份。
    /// 对不上的话下面会抛 <see cref="UpdateRuntimeChangedException"/>，UI 提示走安装包。
    /// </summary>
    private static void EnsureUpdateRuntimeMatches(UpdateRelease release)
    {
        string installed = UpdateRuntimeIdentity.Capture(AppContext.BaseDirectory);
        if (!UpdateRuntimeIdentity.Matches(installed, release.Runtime) || !release.HasRequiredFonts(AppContext.BaseDirectory))
            throw new UpdateRuntimeChangedException(installed, release.Runtime);
    }

    /// <summary>取某个版本的 release notes 原文；取不到返回空结果（没有日志不该挡住更新）。</summary>
    private async Task<UpdateNotesResult> FetchUpdateNotesAsync(string version, Uri? feedUri, CancellationToken cancellation)
    {
        string repo = _settingsSession.Current.Updates.NotesRepo;
        return await UpdateNotesClient.FetchAsync(version, feedUri, repo, cancellation).ConfigureAwait(true);
    }

    private async void UpdateInstallRequested(object? sender, EventArgs args)
    {
        if (_closed || _updateOperation.Busy || _updateFeed is null || _availableUpdate is null)
            return;
        await InstallReleaseAsync(_availableUpdate).ConfigureAwait(true);
    }

    private async Task InstallReleaseAsync(UpdateRelease release)
    {
        if (_closed || _exitRequested || _updateOperation.Busy || _updateFeed is null || _startupUpdate.Restoring)
            return;
        if (GameOrLaunchActive || _portOperation.IsBusy)
        {
            ShowLauncherNotice("launcher.busy", _text.Get("updates"), _text.Get("shaderCleanupBusy"));
            return;
        }

        // 用户主动安装（含面板里的「仍然安装」）：把「该版本不再提醒」与旧回退屏蔽状态一并清掉。
        if (string.Equals(_settingsSession.Current.Updates.SkippedTag, release.Version, StringComparison.OrdinalIgnoreCase))
        {
            if (!UpdatePreferenceSaved(_updateWrites.SkipVersion(string.Empty))) return;
        }
        if (UpdateWatchdog.TryGetCurrentInstallDirectory() is { } installDirForManual)
            UpdateWatchdog.TryClearRollbackState(installDirForManual);

        using var action = CancellationTokenSource.CreateLinkedTokenSource(_modules.Token);
        if (!_updateOperation.TryBegin(action)) return;
        bool installFailed = false;
        try
        {
            PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Downloading, release.Version,
                IsWorking: true, SourceConfigured: true));
            bool launched = await DownloadAndStartUpdateAsync(release, action.Token,
                (received, total) =>
                {
                    if (_closed || action.IsCancellationRequested || total <= 0)
                        return;
                    double percent = Math.Clamp(received * 100d / total, 0, 100);
                    PreferencesPane.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_closed && !action.IsCancellationRequested && _updateOperation.Owns(action))
                            PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Downloading, release.Version,
                                percent, IsWorking: true, SourceConfigured: true));
                    });
                }, () => PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.StartingHelper, release.Version,
                    IsWorking: true, SourceConfigured: true)));
            if (!launched)
                return;
            _updateOperation.End(action);
            CloseForUpdate();
        }
        catch (UpdateRuntimeChangedException error)
        {
            if (!_closed)
            {
                installFailed = true;
                // 自更新 zip 不带运行时：这次发版的运行时和本机装的不一样，只能走安装包。
                LauncherLog.Write("update", $"更新需要重新安装（本机 {error.Installed} / 清单 {error.Required}）");
                PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Failed, release.Version,
                    CanInstall: true, SourceConfigured: true));
                await ShowErrorDialogAsync(_text.Get("updates"), _text.Get("updateRequiresReinstall"))
                    .ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException) when (action.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
            or InvalidDataException or System.Security.Cryptography.CryptographicException or JsonException
            or ArgumentException or UnauthorizedAccessException or SecurityException or Win32Exception)
        {
            if (!_closed)
            {
                installFailed = true;
                PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Failed, release.Version,
                    CanInstall: true, SourceConfigured: true));
                await ShowErrorDialogAsync(_text.Get("updates"), UpdateFailureMessage(error))
                    .ConfigureAwait(true);
            }
        }
        finally
        {
            _updateOperation.End(action);
            if (!_closed && !_updateOperation.Busy && _availableUpdate is { } candidate)
            {
                var activity = installFailed ? UpdateUiActivity.Failed : _verifiedUpdatePackage?.Matches(candidate) == true
                    ? UpdateUiActivity.ReadyToInstall : UpdateUiActivity.Available;
                PublishUpdateState(new UpdateUiSnapshot(activity, candidate.Version, CanInstall: true, SourceConfigured: true));
            }
        }
    }

    private string UpdateFailureMessage(Exception error) => error is UpdateHelperPathTooLongException
        ? _text.Get("updateHelperPathTooLong")
        : _text.Get("updateFailed") + "\n" + error.Message;

    /// <summary>
    /// 快照发出去之前补两样只读上下文：release 日志与「该版本不再提醒」的版本号。
    /// 设置页的更新面板靠它们显示日志预览与「已忽略 + 仍然安装」。
    /// </summary>
    private void PublishUpdateState(UpdateUiSnapshot snapshot)
    {
        // "Ready" promises an automatic exit handoff. A downloaded package alone is
        // still installable explicitly, including after switching to prompt/manual.
        if (snapshot.Activity is UpdateUiActivity.ReadyToInstall or UpdateUiActivity.Available
            && _availableUpdate is { } release)
            snapshot = snapshot with { Activity = ReadyForExit(release)
                ? UpdateUiActivity.ReadyToInstall : UpdateUiActivity.Available };
        _lastUpdateSnapshot = snapshot;
        RefreshTitleUpdates();
        string? notes = _availableUpdateNotes;
        var updateSettings = _settingsSession.Current.Updates;
        string? skipped = updateSettings.SkippedTag;
#if DEBUG
        notes = _demoUpdateNotes ?? notes;
        skipped = _demoSkippedTag ?? skipped;
#endif
        PreferencesPane.SetUpdateSnapshot(snapshot with
            {
                Notes = notes,
                NotesFailed = string.IsNullOrWhiteSpace(notes) && _availableUpdateNotesFailed,
                SkippedTag = skipped,
                ProbeResults = _lastUpdateProbeResults,
                ActiveSourceLabel = _activeUpdateSourceLabel,
                AutoProbeSource = updateSettings.AutoProbeSource,
                PreferredSource = updateSettings.PreferredSource,
                UpdateMode = EffectiveUpdateMode(),
            },
            key => _text.Get(key));
    }

    private static UpdateFeedClient CreateUpdateOperationClient() =>
        new(OnlineOperation.Guard(LauncherConnectionHttp.CreateHandler(LauncherConnectionRuntime.Settings, LauncherNetworkScope.Download)));

    private async Task<bool> DownloadAndStartUpdateAsync(UpdateRelease release, CancellationToken token,
        Action<long, long> progress, Action startingHelper)
    {
        if (_exitRequested || GameOrLaunchActive || _portOperation.IsBusy)
        {
            ShowLauncherNotice("launcher.busy", _text.Get("updates"), _text.Get("shaderCleanupBusy"));
            return false;
        }
        EnsureUpdateRuntimeMatches(release);
        CancelBackgroundDownload();
        string staging = _staging.UpdateStagingDirectory();
        string package;
        var staged = _verifiedUpdatePackage;
        bool reusedStaged = staged?.Matches(release) == true;
        if (reusedStaged)
        {
            package = staged!.FilePath;
            LauncherLog.Write("update", $"复用已验签的后台暂存更新包：{release.Version}");
        }
        else
        {
            using var feed = CreateUpdateOperationClient();
            using (var online = new OnlineOperation(OnlineFeature.Updates, token))
            {
                package = await TrackPackageDownloadAsync(feed, release, staging, token, progress, background: false);
                online.Complete(true);
            }
            if (feed.LastDownloadFeedUri is { } dlFeed)
                LauncherLog.Write("update", $"更新包下载并验签通过：来源 {UpdateFeedClient.FormatSourceLabel(dlFeed)} ({dlFeed.Host})");
        }
        try
        {
            if (_closed || _exitRequested || token.IsCancellationRequested)
                return false;
            _staging.EnsureUpdateDataOutsideInstallation();
            using var handoff = await Task.Run(() => UpdateHelperLauncher.PrepareAsync(release, package,
                LauncherBuildInfo.Version, token, relaunchAfterUpdate: true), token).ConfigureAwait(true);
            if (_closed || _exitRequested || token.IsCancellationRequested || !ReferenceEquals(release, _availableUpdate))
                return false;

            using var operation = _portOperation.TryEnter();
            if (operation is null || GameOrLaunchActive)
            {
                ShowLauncherNotice("launcher.busy", _text.Get("updates"), _text.Get("shaderCleanupBusy"));
                return false;
            }

            _updateHandoffInProgress = true;
            try
            {
                startingHelper();
                using var helper = handoff.Start();
                return true;
            }
            catch
            {
                _updateHandoffInProgress = false;
                throw;
            }
        }
        catch (UpdatePackageChangedException)
        {
            if (reusedStaged && ReferenceEquals(_verifiedUpdatePackage, staged))
                ClearStagedUpdate();
            throw;
        }
        finally
        {
            // Keep a valid staged package available after cancellation or a failed explicit handoff.
            if (!reusedStaged)
                UpdatePackageCleanup.Release(staging, package);
        }
    }

    private static void LogUpdateProbeRanking(IReadOnlyList<UpdateFeedProbeResult> results, Uri? chosenFeed)
    {
        if (results.Count == 0)
            return;
        string summary = string.Join(" · ", results.Select(r =>
            r.Reachable ? $"{r.SourceLabel} {r.LatencyMs}ms" : $"{r.SourceLabel} {r.Error ?? "不可达"}"));
        string chosen = chosenFeed is not null ? $" → 选用 {UpdateFeedClient.FormatSourceLabel(chosenFeed)}" : string.Empty;
        LauncherLog.Write("update", $"更新源延迟测速：{summary}{chosen}");
    }
}
