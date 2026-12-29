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

    private Task ScheduleStartupUpdateCheckAsync(TimeSpan delay) =>
        _modules.Update.RunAsync("startup-update", () => _startupUpdate.RunAsync(
            delay, _modules.Token, LoadStagedUpdateOnStartupAsync, ReadUpdateState,
            interactive => CheckForUpdatesAsync(interactive), ResumeSilentUpdate, () => _resumeSilentUpdate = true));

    /// <summary>
    /// 检查只刷新原位状态。用户主动查看详情时才打开说明对话框。
    /// </summary>
    private async Task CheckForUpdatesAsync(bool interactive, bool verifyRequiredUpdate = false,
        CancellationToken cancellation = default)
    {
        if (cancellation.IsCancellationRequested || _modules.Token.IsCancellationRequested) return;
        if (_startupUpdate.DeferDuringRestore(interactive)) return;
        if (_closed || _exitRequested || _backgroundDownload.Busy || _updateHandoffInProgress
            || (!verifyRequiredUpdate && _requiredDialogId is not null)
            || _updateOperation.Busy
            || (!interactive && !verifyRequiredUpdate && EffectiveUpdateMode() == UpdateSettings.ModeManual))
            return;

        var network = LauncherOnlineStatus.NetworkToken;
        if (network.IsCancellationRequested || LauncherOnlineStatus.ManualOffline)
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

        var settings = _settingsSession.Current.Updates;
        var query = new UpdateDiscovery(!interactive && !verifyRequiredUpdate, settings.AutoProbeSource,
            settings.PreferredSource, RequiredReleaseFilter);
        if (verifyRequiredUpdate && query.RequiredRelease is null) return;
        using var action = CancellationTokenSource.CreateLinkedTokenSource(_modules.Token, cancellation, network);
        if (!_updateOperation.TryBegin(action, automatic: query.Automatic)) return;

        bool Current(out Func<string, bool>? required)
        {
            required = null;
            if (_closed || _exitRequested || action.IsCancellationRequested || !_updateOperation.Owns(action)
                || network != LauncherOnlineStatus.NetworkToken) return false;
            var live = _settingsSession.Current.Updates;
            required = RequiredReleaseFilter;
            return query.StillApplies(EffectiveUpdateMode() == UpdateSettings.ModeManual, live.AutoProbeSource,
                live.PreferredSource, required is not null);
        }

        // Keep a verified package and its identity intact until a signed manifest supersedes it.
        UpdateUiActivity resultActivity = _lastUpdateSnapshot.Activity;
        UpdateRelease? discovered = null;
        try
        {
            PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Checking, IsWorking: true, SourceConfigured: true));
            using var feed = CreateUpdateOperationClient();
            UpdateRelease? release;
            using (var online = new OnlineOperation(OnlineFeature.Updates, action.Token))
            {
                release = await query.CheckAsync(feed, LauncherBuildInfo.Version, action.Token);
                online.Complete(true);
            }
            if (!Current(out var required)) return;

            // A newer advisory could have arrived during a routine check. Never disarm a verified fix
            // or queue an obsolete silent download because a mirror has not caught up.
            if (required is not null && (release is null || !required(release.Version)))
            {
                resultActivity = _availableUpdate is null ? UpdateUiActivity.Failed : UpdateUiActivity.Available;
                return;
            }
            if (query.AutoProbe)
                LogUpdateProbeRanking(feed.LastProbeResults, release?.FeedUri ?? feed.LastActiveFeedUri);
            else if (feed.LastActiveFeedUri is { } activeFeed)
                LauncherLog.Write("update", $"更新源（固定模式，未测速）：使用 {UpdateFeedClient.FormatSourceLabel(activeFeed)} ({activeFeed.Host})");

            _lastUpdateProbeResults = query.AutoProbe ? feed.LastProbeResults : [];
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

            var rollback = UpdateDiscovery.CheckRollback(release.Version);
            _updateBlockedByRollback = rollback.Blocked;
            if (rollback.ClearedVersion is { } cleared)
                LauncherLog.Write("update", $"发现更新版本 {release.Version}，已自动清除曾触发回退版本 {cleared} 的跳过状态");
            else if (rollback.Blocked && !interactive)
                LauncherLog.Write("update", $"已跳过曾触发自动回退的版本 {release.Version}");

            _lastVerifiedManifest = release;
            discovered = release;
        }
        catch (OperationCanceledException) when (action.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
            or InvalidDataException or CryptographicException or JsonException or ArgumentException or OperationCanceledException)
        {
            if (!Current(out _)) return;
            LauncherLog.Write("update", $"检查更新失败：{error.GetType().Name}");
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
                if (!_closed && !_exitRequested && !_backgroundDownload.Busy)
                    PublishUpdateState(new UpdateUiSnapshot(resultActivity,
                        _availableUpdate?.Version, CanInstall: _availableUpdate is not null,
                        SourceConfigured: UpdateTrustConfiguration.Compiled.IsConfigured));
                // Download checks the same single-operation guard. Release it before scheduling,
                // and never wait on optional release notes to advance the update.
                if (!_closed && !_exitRequested && discovered is not null && !action.IsCancellationRequested
                    && network == LauncherOnlineStatus.NetworkToken)
                {
                    ResumeSilentUpdate();
                    _ = _modules.Update.RunAsync("update.notes", () => CompleteUpdateNotesAsync(discovered, _modules.Token));
                }
            }
        }
    }

    private async Task CompleteUpdateNotesAsync(UpdateRelease release, CancellationToken cancellation)
    {
        var network = LauncherOnlineStatus.NetworkToken;
        if (network.IsCancellationRequested) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellation, network);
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
            LauncherLog.Write("update", $"读取版本说明失败：{error.GetType().Name}");
            result = new(null, true);
        }
        finally
        {
            _updateNotesRequest.End(request);
        }
        if (_closed || _exitRequested || request.IsCancellationRequested || network != LauncherOnlineStatus.NetworkToken
            || !ReferenceEquals(release, _availableUpdate))
            return;
        _availableUpdateNotes = result.Notes;
        _availableUpdateNotesFailed = result.Failed;
        PublishUpdateState(_lastUpdateSnapshot);
    }

    // Only a prepared helper can promise automatic installation at exit.
    private UpdateUiSnapshot WithExitReadiness(UpdateUiSnapshot snapshot) =>
        snapshot.Activity is UpdateUiActivity.ReadyToInstall or UpdateUiActivity.Available
            && _availableUpdate is { } release
            ? snapshot with { Activity = ReadyForExit(release)
                ? UpdateUiActivity.ReadyToInstall : UpdateUiActivity.Available }
            : snapshot;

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
                _ = _modules.Update.RunAsync("update.prepare", () => PrepareSilentUpdateAsync(package));
            return;
        }
        if (!LauncherOnlineStatus.ManualOffline)
            _ = _modules.Update.RunAsync("update.download", () => StartBackgroundDownloadAsync(release));
    }
}
