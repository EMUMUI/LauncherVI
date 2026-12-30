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
            interactive => CheckForUpdatesAsync(interactive), ResumeSilentUpdate, _startupUpdate.Defer));

    /// <summary>
    /// 检查只刷新原位状态。用户主动查看详情时才打开说明对话框。
    /// </summary>
    private async Task CheckForUpdatesAsync(bool interactive, bool verifyRequiredUpdate = false,
        CancellationToken cancellation = default)
    {
        if (cancellation.IsCancellationRequested || _modules.Token.IsCancellationRequested) return;
        if (_startupUpdate.DeferDuringRestore(interactive)) return;
        var network = LauncherOnlineStatus.NetworkToken;
        switch (UpdateDiscovery.Admit(interactive, verifyRequiredUpdate,
            _closed || _exitRequested || _backgroundDownload.Busy || _updateHandoffInProgress || _updateOperation.Busy,
            _requiredDialogId is not null, EffectiveUpdateMode() == UpdateSettings.ModeManual,
            network.IsCancellationRequested || LauncherOnlineStatus.ManualOffline,
            _updateFeed is not null && UpdateTrustConfiguration.Compiled.IsConfigured))
        {
            case UpdateDiscovery.Admission.Skip:
                return;
            case UpdateDiscovery.Admission.Offline:
                PreferencesPane.ShowLauncherCheckHint(_text.Get("updateCheckOfflineHint"));
                return;
            case UpdateDiscovery.Admission.NotConfigured:
                PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.NotConfigured));
                PreferencesPane.ShowLauncherCheckHint(_text.Get("updateNotConfiguredHint"));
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
            if (_closed || _exitRequested || action.IsCancellationRequested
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
            if (!_updateOperation.Owns(action) || !Current(out var required)) return;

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
            if (!_updateOperation.Owns(action) || !Current(out _)) return;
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
                bool CanContinue(UpdateRelease release) =>
                    !_updateOperation.Busy && ReferenceEquals(release, _availableUpdate)
                    && Current(out var filter) && (filter is null || filter(release.Version));

                if (discovered is not null && CanContinue(discovered))
                {
                    ResumeSilentUpdate();
                    if (CanContinue(discovered))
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
        StartupUpdateCheck.Eligible(EffectiveUpdateMode() == UpdateSettings.ModeSilent,
            RequiredReleaseFilter is not null || RequiredUpdateBlocking, _updateBlockedByRollback,
            _settingsSession.Current.Updates.SkippedTag, release.Version);

    private void ResumeSilentUpdate()
    {
        bool busy = _closed || _exitRequested || _updateHandoffInProgress || _updateOperation.Busy || _backgroundDownload.Busy;
        var release = _availableUpdate;
        var package = _verifiedUpdatePackage;
        bool eligible = !busy && !_startupUpdate.Restoring && release is not null && EligibleForSilentUpdate(release);
        var next = _startupUpdate.Resume(GameOrLaunchActive, busy, eligible, _preparingUpdate.Busy,
            eligible && package?.Matches(release!) == true, _preparedUpdate is not null, LauncherOnlineStatus.ManualOffline);
        if (next == StartupUpdateCheck.Next.Prepare && package is not null)
            _ = _modules.Update.RunAsync("update.prepare", () => PrepareSilentUpdateAsync(package));
        else if (next == StartupUpdateCheck.Next.Download && release is not null)
            _ = _modules.Update.RunAsync("update.download", () => StartBackgroundDownloadAsync(release));
    }
}
