using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using LauncherVI.Engine;
using LauncherVI.Updates;

namespace LauncherVI;

public sealed partial class MainWindow
{
    private readonly StartupUpdateCheck _startupUpdate = new();
    private readonly UpdateOperation _updateNotesRequest = new();

    private StartupUpdateCheck.State ReadUpdateState() => new(_availableUpdate, _closed || _exitRequested,
        EffectiveUpdateMode() == UpdateSettings.ModeManual, _preparedUpdate is not null,
        GameOrLaunchActive, _preparingUpdate.Busy);

    /// <summary>
    /// 检查只刷新原位状态。用户主动查看详情时才打开说明对话框。
    /// </summary>
    private async Task CheckForUpdatesAsync(bool interactive, bool verifyRequiredUpdate = false,
        CancellationToken cancellation = default)
    {
        if (_startupUpdate.DeferDuringRestore(interactive)) return;
        if (_closed || _exitRequested || _backgroundDownload.Busy || _updateHandoffInProgress
            || (!verifyRequiredUpdate && _requiredDialogId is not null)
            || _updateOperation.Busy
            || (!interactive && !verifyRequiredUpdate && EffectiveUpdateMode() == UpdateSettings.ModeManual))
            return;

        if (LauncherOnlineStatus.ManualOffline)
        {
            if (interactive)
                PreferencesPane.ShowLauncherCheckHint(_text.Get("updateCheckOfflineHint"));
            return;
        }
        if (_updateFeed is null || !UpdateTrustConfiguration.Compiled.IsConfigured)
        {
            if (interactive)
            {
                PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.NotConfigured));
                PreferencesPane.ShowLauncherCheckHint(_text.Get("updateNotConfiguredHint"));
            }
            return;
        }

        using var action = CancellationTokenSource.CreateLinkedTokenSource(_modules.Token, cancellation);
        if (!_updateOperation.TryBegin(action, automatic: !interactive && !verifyRequiredUpdate)) return;
        // Keep a verified package and its identity intact until a signed manifest supersedes it.
        UpdateUiActivity resultActivity = _lastUpdateSnapshot.Activity;
        UpdateRelease? discovered = null;
        try
        {
            PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Checking, IsWorking: true, SourceConfigured: true));
            var updateSettings = _settingsSession.Current.Updates;
            bool autoProbe = updateSettings.AutoProbeSource;
            string preferredSource = updateSettings.PreferredSource;
            using var feed = CreateUpdateOperationClient();
            var accepted = RequiredReleaseFilter;
            if (verifyRequiredUpdate && accepted is null) return;
            UpdateRelease? release;
            using (var online = new OnlineOperation(OnlineFeature.Updates, action.Token))
            {
                release = await feed.CheckAsync(LauncherBuildInfo.Version, autoProbe, preferredSource, action.Token, accepted);
                online.Complete(true);
            }
            if (_closed || action.IsCancellationRequested || _exitRequested
                || (!interactive && !verifyRequiredUpdate && EffectiveUpdateMode() == UpdateSettings.ModeManual))
                return;

            // A newer advisory could have arrived during a routine check. Never disarm a verified fix
            // or queue an obsolete silent download because a mirror has not caught up.
            if (RequiredReleaseFilter is { } required && (release is null || !required(release.Version)))
            {
                resultActivity = _availableUpdate is null ? UpdateUiActivity.Failed : UpdateUiActivity.Available;
                return;
            }
            if (verifyRequiredUpdate && RequiredReleaseFilter is null) return;
            if (autoProbe)
                LogUpdateProbeRanking(feed.LastProbeResults, release?.FeedUri ?? feed.LastActiveFeedUri);
            else if (feed.LastActiveFeedUri is { } activeFeed)
                LauncherLog.Write("update", $"更新源（固定模式，未测速）：使用 {UpdateFeedClient.FormatSourceLabel(activeFeed)} ({activeFeed.Host})");

            _lastUpdateProbeResults = autoProbe ? feed.LastProbeResults : [];
            _activeUpdateSourceLabel = release is not null
                ? UpdateFeedClient.FormatSourceLabel(release.FeedUri)
                : feed.LastActiveFeedUri is { } verifiedFeed
                    ? UpdateFeedClient.FormatSourceLabel(verifiedFeed)
                    : feed.LastProbeResults.FirstOrDefault(r => r.Reachable)?.SourceLabel;
            if (_verifiedUpdatePackage is { } previous && (release is null || !previous.Matches(release)))
                ClearStagedUpdate();
            _updateNotesRequest.Stop();
            _availableUpdate = release;
            _lastVerifiedManifest = null;
            _availableUpdateNotes = null;
            _availableUpdateNotesFailed = false;
            _updateBlockedByRollback = false;
            if (release is null)
            {
                resultActivity = UpdateUiActivity.UpToDate;
                LauncherLog.Write("update", $"检查更新：签名清单验签通过，本机 {LauncherBuildInfo.Version} 已是最新");
                return;
            }

            resultActivity = _verifiedUpdatePackage?.Matches(release) == true
                ? UpdateUiActivity.ReadyToInstall : UpdateUiActivity.Available;
            LauncherLog.Write("update", $"检查更新：发现新版本 {release.Version}（来源 {UpdateFeedClient.FormatSourceLabel(release.FeedUri)} / {release.FeedUri.Host}）");

            if (UpdateWatchdog.TryGetCurrentInstallDirectory() is { } installDir)
            {
                RollbackStateRecord? rollbackState = UpdateWatchdog.TryReadRollbackState(installDir);
                _updateBlockedByRollback = UpdateWatchdog.ShouldSuppressAutoUpdate(rollbackState, release.Version, out bool shouldClearRollbackState);
                if (shouldClearRollbackState)
                {
                    UpdateWatchdog.TryClearRollbackState(installDir);
                    LauncherLog.Write("update", $"发现更新版本 {release.Version}，已自动清除曾触发回退版本 {rollbackState!.BlockedVersion} 的跳过状态");
                }
                else if (_updateBlockedByRollback && !interactive)
                {
                    LauncherLog.Write("update", $"已跳过曾触发自动回退的版本 {release.Version}");
                }
            }

            _lastVerifiedManifest = release;
            discovered = release;
        }
        catch (OperationCanceledException) when (action.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
            or InvalidDataException or CryptographicException or JsonException or ArgumentException or OperationCanceledException)
        {
            LauncherLog.Write("update", $"检查更新失败：{error.Message}");
            resultActivity = !interactive && _verifiedUpdatePackage is { } fallback
                && _availableUpdate is { } current && fallback.Matches(current)
                ? UpdateUiActivity.Available : UpdateUiActivity.Failed;
            if (!_closed && interactive)
                ShowLauncherNotice("launcher.check", _text.Get("updates"), _text.Get("updateFailed"));
        }
        finally
        {
            if (_updateOperation.End(action))
            {
                if (!_closed && !_backgroundDownload.Busy)
                    PublishUpdateState(new UpdateUiSnapshot(resultActivity,
                        _availableUpdate?.Version, CanInstall: _availableUpdate is not null,
                        SourceConfigured: UpdateTrustConfiguration.Compiled.IsConfigured));
                // Download checks the same single-operation guard. Release it before scheduling,
                // and never wait on optional release notes to advance the update.
                if (!_closed && !_exitRequested && discovered is not null && !action.IsCancellationRequested)
                {
                    ResumeSilentUpdate();
                    _ = CompleteUpdateNotesAsync(discovered, _modules.Token);
                }
            }
        }
    }

    private async Task CompleteUpdateNotesAsync(UpdateRelease release, CancellationToken cancellation)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        _updateNotesRequest.Stop();
        if (!_updateNotesRequest.TryBegin(request)) return;
        UpdateNotesResult result;
        try
        {
            result = await FetchUpdateNotesAsync(release.Version, release.FeedUri, request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
            or InvalidDataException or JsonException or ArgumentException or OperationCanceledException)
        {
            LauncherLog.Write("update", $"读取版本说明失败：{error.Message}");
            result = new(null, true);
        }
        finally
        {
            _updateNotesRequest.End(request);
        }
        if (_closed || request.IsCancellationRequested || !ReferenceEquals(release, _availableUpdate))
            return;
        _availableUpdateNotes = result.Notes;
        _availableUpdateNotesFailed = result.Failed;
        PublishUpdateState(_lastUpdateSnapshot);
    }

    private bool ReadyForExit(UpdateRelease release) => _preparedUpdate is not null
        && EligibleForSilentUpdate(release) && _verifiedUpdatePackage?.Matches(release) == true;

    private bool EligibleForSilentUpdate(UpdateRelease release) =>
        RequiredReleaseFilter is null && !RequiredUpdateBlocking && EffectiveUpdateMode() == UpdateSettings.ModeSilent && !_updateBlockedByRollback
        && !string.Equals(_settingsSession.Current.Updates.SkippedTag, release.Version, StringComparison.OrdinalIgnoreCase);

    private void ResumeSilentUpdate()
    {
        if (_startupUpdate.Waiting && !GameOrLaunchActive)
        {
            _resumeSilentUpdate = false;
            _startupUpdate.Wake();
        }
        if (_closed || _exitRequested || _updateHandoffInProgress || _updateOperation.Busy || _backgroundDownload.Busy || _startupUpdate.Restoring
            || _availableUpdate is not { } release || !EligibleForSilentUpdate(release))
            return;

        if (GameOrLaunchActive)
        {
            _resumeSilentUpdate = true;
            return;
        }

        // If the previous preparation is still unwinding, its finally block will resume.
        if (_preparingUpdate.Busy) return;
        _resumeSilentUpdate = false;
        if (_verifiedUpdatePackage is { } package && package.Matches(release))
        {
            if (_preparedUpdate is null)
                _ = PrepareSilentUpdateAsync(package);
            return;
        }
        if (!LauncherOnlineStatus.ManualOffline)
            _ = StartBackgroundDownloadAsync(release);
    }
}
