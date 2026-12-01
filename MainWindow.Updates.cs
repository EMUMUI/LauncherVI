using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using LauncherVI.Updates;

namespace LauncherVI;

public sealed partial class MainWindow
{
    private UpdateFeedClient? _updateFeed;
    private UpdateRelease? _availableUpdate;
    private string? _verifiedUpdatePackage;
    private CancellationTokenSource? _updateAction;

    private void InitializeUpdateSupport()
    {
        _ = ReclaimPreviousUpdateFilesAsync(_lifetime.Token);
        try
        {
            if (!UpdateTrustConfiguration.Compiled.IsConfigured)
            {
                PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.NotConfigured));
                return;
            }

            _updateFeed = new UpdateFeedClient();
            PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Idle, SourceConfigured: true));
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or CryptographicException)
        {
            PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Failed));
        }
    }

    private static async Task ReclaimPreviousUpdateFilesAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Do not contend with the health handshake or make startup wait on disk I/O.
            await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
            UpdateHelperLauncher.CleanupPreviousRuns();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private void DisposeUpdateSupport()
    {
        _updateAction?.Cancel();
        _updateAction?.Dispose();
        _updateAction = null;
        _updateFeed?.Dispose();
        _updateFeed = null;
    }

    private async void UpdateCheckRequested(object? sender, EventArgs args)
    {
        if (_closed || _updateAction is not null)
            return;

        if (_updateFeed is null || !UpdateTrustConfiguration.Compiled.IsConfigured)
        {
            PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.NotConfigured));
            return;
        }

        using var action = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _updateAction = action;
        _availableUpdate = null;
        _verifiedUpdatePackage = null;
        UpdateUiActivity resultActivity = UpdateUiActivity.UpToDate;
        PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Checking, IsWorking: true, SourceConfigured: true));
        try
        {
            using var feed = CreateUpdateOperationClient();
            UpdateRelease? release = await feed.CheckAsync(LauncherBuildInfo.Version, action.Token);
            if (_closed || action.IsCancellationRequested)
                return;

            _availableUpdate = release;
            if (release is null)
            {
                resultActivity = UpdateUiActivity.UpToDate;
                return;
            }

            resultActivity = UpdateUiActivity.Available;
            ShowLauncherNotice(_text.Get("updateAvailable"), string.Format(_text.Get("updateAvailableFormat"), release.Version));
        }
        catch (OperationCanceledException) when (action.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
            or InvalidDataException or System.Security.Cryptography.CryptographicException or JsonException or ArgumentException)
        {
            if (!_closed)
            {
                resultActivity = UpdateUiActivity.Failed;
                ShowLauncherNotice(_text.Get("updates"), _text.Get("updateFailed"));
            }
        }
        finally
        {
            if (ReferenceEquals(_updateAction, action))
            {
                _updateAction = null;
                if (!_closed)
                    PublishUpdateState(new UpdateUiSnapshot(resultActivity,
                        _availableUpdate?.Version, CanInstall: _availableUpdate is not null,
                        SourceConfigured: UpdateTrustConfiguration.Compiled.IsConfigured));
            }
        }
    }

    private async void UpdateInstallRequested(object? sender, EventArgs args)
    {
        if (_closed || _updateAction is not null || _updateFeed is null || _availableUpdate is null)
            return;

        using var action = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _updateAction = action;
        UpdateRelease release = _availableUpdate;
        bool installFailed = false;
        PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Downloading, release.Version,
            IsWorking: true, SourceConfigured: true));
        try
        {
            using var feed = CreateUpdateOperationClient();
            _verifiedUpdatePackage = await feed.DownloadVerifiedAsync(release, UpdateStagingDirectory(), action.Token,
                (received, total) =>
                {
                    if (_closed || action.IsCancellationRequested || total <= 0)
                        return;
                    double percent = Math.Clamp(received * 100d / total, 0, 100);
                    PreferencesPane.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_closed && !action.IsCancellationRequested && ReferenceEquals(_updateAction, action))
                            PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.Downloading, release.Version,
                                percent, IsWorking: true, SourceConfigured: true));
                    });
                });
            if (_closed || action.IsCancellationRequested)
                return;

            PublishUpdateState(new UpdateUiSnapshot(UpdateUiActivity.StartingHelper, release.Version,
                IsWorking: true, SourceConfigured: true));
            await UpdateHelperLauncher.LaunchAsync(release, _verifiedUpdatePackage, LauncherBuildInfo.Version, action.Token);
            _updateAction = null;
            Close();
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
                ShowLauncherNotice(_text.Get("updates"), _text.Get("updateFailed"));
            }
        }
        finally
        {
            if (ReferenceEquals(_updateAction, action))
                _updateAction = null;
            if (!_closed && _updateAction is null && _availableUpdate is not null)
                PublishUpdateState(new UpdateUiSnapshot(installFailed ? UpdateUiActivity.Failed : UpdateUiActivity.Available,
                    _availableUpdate.Version, CanInstall: true, SourceConfigured: true));
        }
    }

    private void PublishUpdateState(UpdateUiSnapshot snapshot) =>
        PreferencesPane.SetUpdateSnapshot(snapshot, key => _text.Get(key));

    private static UpdateFeedClient CreateUpdateOperationClient() =>
        new(LauncherConnectionHttp.CreateHandler(LauncherConnectionRuntime.Settings, LauncherNetworkScope.Download));
    private static string UpdateStagingDirectory()
    {
        string? configured = Environment.GetEnvironmentVariable("LAUNCHER_UPDATE_DATA_DIR");
        string root = configured is not null && Path.IsPathFullyQualified(configured)
            ? Path.GetFullPath(configured)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ramirinko", "LauncherVI", "Updates");
        string staging = Path.Combine(root, "staging");
        EnsureUpdatePath(staging);
        Directory.CreateDirectory(staging);
        EnsureUpdatePath(staging);
        return staging;
    }

    private static void EnsureUpdatePath(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            if (!Directory.Exists(current) && !File.Exists(current))
                continue;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Update staging cannot use a reparse point.");
        }
    }

    private async Task ReportUpdateHealthIfRequestedAsync()
    {
        try
        {
            string[] arguments = Environment.GetCommandLineArgs().Skip(1).ToArray();
            await UpdateHealthReporter.ReportIfRequestedAsync(arguments, _lifetime.Token);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or TimeoutException or ArgumentException)
        {
            Trace.TraceError("Update health handshake failed: {0}", error.GetType().Name);
        }
    }
}
