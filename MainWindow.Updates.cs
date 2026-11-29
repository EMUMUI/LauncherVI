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
        try
        {
            if (!UpdateTrustConfiguration.Compiled.IsConfigured)
            {
                PreferencesPane.SetUpdateState(_text.Get("updateSourceNotConfigured"));
                return;
            }

            _updateFeed = new UpdateFeedClient();
            PreferencesPane.SetUpdateState(_text.Get("updateLatest"));
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or CryptographicException)
        {
            PreferencesPane.SetUpdateState(_text.Get("updateFailed"));
        }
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
            PreferencesPane.SetUpdateState(_text.Get("updateSourceNotConfigured"));
            return;
        }

        using var action = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _updateAction = action;
        string resultStatus = _text.Get("updateLatest");
        PreferencesPane.SetUpdateState(_text.Get("updateChecking"), isWorking: true);
        try
        {
            using var feed = CreateUpdateOperationClient();
            UpdateRelease? release = await feed.CheckAsync(LauncherBuildInfo.Version, action.Token);
            if (_closed || action.IsCancellationRequested)
                return;

            _availableUpdate = release;
            _verifiedUpdatePackage = null;
            if (release is null)
            {
                resultStatus = _text.Get("updateLatest");
                return;
            }

            resultStatus = _text.Get("updateAvailable");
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
                resultStatus = _text.Get("updateFailed");
                ShowLauncherNotice(_text.Get("updates"), _text.Get("updateFailed"));
            }
        }
        finally
        {
            if (ReferenceEquals(_updateAction, action))
            {
                _updateAction = null;
                if (!_closed)
                    PreferencesPane.SetUpdateState(resultStatus,
                        _availableUpdate?.Version, canInstall: _availableUpdate is not null);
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
        PreferencesPane.SetUpdateState(_text.Get("updateDownloading"), release.Version, isWorking: true);
        try
        {
            using var feed = CreateUpdateOperationClient();
            _verifiedUpdatePackage = await feed.DownloadVerifiedAsync(release, UpdateStagingDirectory(), action.Token);
            if (_closed || action.IsCancellationRequested)
                return;

            PreferencesPane.SetUpdateState(_text.Get("updateStartingHelper"), release.Version, isWorking: true);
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
                PreferencesPane.SetUpdateState(_text.Get("updateFailed"), release.Version, canInstall: true);
                ShowLauncherNotice(_text.Get("updates"), _text.Get("updateFailed"));
            }
        }
        finally
        {
            if (ReferenceEquals(_updateAction, action))
                _updateAction = null;
            if (!_closed && _updateAction is null && _availableUpdate is not null)
                PreferencesPane.SetUpdateState(installFailed ? _text.Get("updateFailed") : _text.Get("updateAvailable"),
                    _availableUpdate.Version, canInstall: true);
        }
    }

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
