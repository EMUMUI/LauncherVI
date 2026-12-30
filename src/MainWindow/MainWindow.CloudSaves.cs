using LauncherVI.Engine;
using Microsoft.UI.Xaml.Controls;

namespace LauncherVI;

public sealed partial class MainWindow
{
    private int _cloudPreferenceRevision;
    private bool _cloudSignInPending;
    private CancellationTokenSource? _exitBackup;

    private bool CloudSavesEnabled() => LauncherCloudSaveClient.Capture(_renewal.ForAiAsync) is not null &&
        CloudSaveConsent.IsEnabled(_settingsSession.Current.Saves.CloudBackupOwner, LauncherAccountClient.CurrentSession.Uid);

    private async Task SetCloudSavesAsync(bool enabled, CancellationToken token)
    {
        if (_closed || token.IsCancellationRequested || _cloudSignInPending) return;
        long? previous = _settingsSession.Current.Saves.CloudBackupOwner;
        if (enabled && LauncherCloudSaveClient.Capture(_renewal.ForAiAsync) is null)
        {
            if (LauncherOnlineStatus.AccountsDisabled || LauncherOnlineStatus.ManualOffline ||
                _account is not null || _signIn is not null)
            {
                ShowLauncherNotice("saves.login", _text.Get("savesCloudTitle"), _text.Get(
                    LauncherOnlineStatus.AccountsDisabled ? "accountIpDisabled" : "accountUnavailable"));
                return;
            }
            _cloudSignInPending = true;
            try { await _modules.Account.RunAsync("account.cloud-login", () => SignInAccountAsync(token)); }
            finally { _cloudSignInPending = false; }
            if (_closed || token.IsCancellationRequested || _account is null ||
                _account.Uid != LauncherAccountClient.CurrentSession.Uid ||
                LauncherCloudSaveClient.Capture(_renewal.ForAiAsync) is null) return;
        }
        long owner = enabled ? LauncherAccountClient.CurrentSession.Uid : 0;
        if (enabled && owner <= 0) return;
        if (CloudSaveConsent.Commit(_settingsSession, previous, owner))
        {
            _cloudPreferenceRevision++;
            _exitBackup?.Cancel();
        }
        else ShowLauncherNotice("saves.preference", _text.Get("savesCloudTitle"), _text.Get("savesCloudChoiceFailed"));
        PreferencesPane.RefreshCloudSaveAccess();
    }

    private async Task AskCloudSavesAsync(CancellationToken token)
    {
        if (!CloudSaveConsent.ShouldAsk(_settingsSession.Current.Saves.CloudBackupOwner) || Root.XamlRoot is not { } root) return;
        using var scope = EnterPreLaunchDialogScope();
        var client = LauncherCloudSaveClient.Capture(_renewal.ForAiAsync);
        var theme = LauncherDialogTheme.FromPalette(GetShellPalette(), _appearance.WindowStyle == AppearanceWindowStyle.Windows11);
        var dialog = CloudSaveConsent.Create(root, theme, _text, client is not null);
        AttachDialogBackSound(dialog);
        var dispatcher = DispatcherQueue;
        using var registration = token.Register(() => dispatcher.TryEnqueue(() => { if (dialog.IsLoaded) dialog.Hide(); }));
        bool Current() => !_closed && !token.IsCancellationRequested &&
            CloudSaveConsent.ShouldAsk(_settingsSession.Current.Saves.CloudBackupOwner);
        var result = await LauncherDialog.TryShowSerializedAsync(dialog, "saves", Current);
        if (!Current()) return;
        if (result == ContentDialogResult.Secondary) await SetCloudSavesAsync(false, token);
        else if (result == ContentDialogResult.Primary && (client is null || client.IsCurrent))
            await SetCloudSavesAsync(true, token);
    }

    private async Task<CloudBackupSession?> PrepareCloudSaveAsync(string repo, LaunchPlan plan, CancellationToken token)
    {
        CloudBackupSession? backup = null;
        await _modules.Save.RunAsync("saves.prepare", async () =>
        {
            await AskCloudSavesAsync(token);
            if (token.IsCancellationRequested || !CloudSavesEnabled() ||
                LauncherCloudSaveClient.Capture(_renewal.ForAiAsync) is not { } client) return;
            var settings = _settingsSession.Current;
            int revision = _cloudPreferenceRevision;
            var run = await Task.Run(() => CloudSaveRun.Capture(settings, repo, plan, token), token);
            if (run is not null && client.IsCurrent) backup = new(run, client, revision);
        });
        return backup;
    }

    private async Task BackupAfterGameAsync(CloudBackupSession backup)
    {
        using var work = CancellationTokenSource.CreateLinkedTokenSource(_modules.Save.Token);
        _exitBackup?.Cancel();
        _exitBackup = work;
        try
        {
            await backup.UploadLatestAsync(new(_portOperation, _settingsSession.Read),
                () => !_closed && backup.Revision == _cloudPreferenceRevision && CloudSavesEnabled(),
                _infoWindowClient.BeginCloudBackup, work.Token);
        }
        finally { if (ReferenceEquals(_exitBackup, work)) _exitBackup = null; }
    }
}
