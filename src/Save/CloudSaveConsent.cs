using LauncherVI.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace LauncherVI;

internal static class CloudSaveConsent
{
    internal static bool ShouldAsk(long? owner) => owner is null;
    internal static bool IsEnabled(long? owner, long uid) => uid > 0 && owner == uid;

    internal static bool Commit(WindowSettings settings, long? expected, long owner) =>
        settings.TryCommit(draft =>
        {
            if (settings.Current.Saves.CloudBackupOwner != expected || draft.Saves.CloudBackupOwner != expected)
                return false;
            draft.Saves.CloudBackupOwner = owner;
            return true;
        }, (live, saved) => live.Saves.CloudBackupOwner = saved.Saves.CloudBackupOwner);

    internal static ContentDialog Create(XamlRoot root, LauncherDialogTheme theme, LauncherText text, bool loggedIn)
    {
        var dialog = LauncherDialog.Create(root, theme, text.Get("savesCloudAsk"),
            LauncherDialog.Scroll(LauncherDialog.Text(text.Get("savesCloudAskBody"), theme)),
            primaryButtonText: text.Get(loggedIn ? "savesCloudEnable" : "savesCloudSignInEnable"),
            secondaryButtonText: text.Get("savesCloudDecline"), closeButtonText: text.Get("savesCloudLater"),
            defaultButton: ContentDialogButton.Close);
        AutomationProperties.SetAutomationId(dialog, "SavesCloudFirstLaunch");
        return dialog;
    }
}

internal sealed record CloudBackupSession(CloudSaveRun Run, LauncherCloudSaveClient Client, int Revision)
{
    internal async Task UploadLatestAsync(SaveAccess access, Func<bool> allowed, Func<Action<bool?>> show,
        CancellationToken token)
    {
        bool Current() => !token.IsCancellationRequested && Client.IsCurrent && allowed();
        if (!Current()) return;
        var settings = access.ReadSettings();
        var slot = await Task.Run(() => Run.LatestChange(settings, token), token);
        if (slot is null || !Current()) return;
        var finish = show();
        bool success = false;
        try
        {
            var zip = await Task.Run(() => LauncherSaves.PackCloudSave(access, settings, Run.Scope, slot, token), token);
            if (!Current() || !Run.Scope.Matches(access.ReadSettings())) return;
            await Client.UploadAsync(slot.Id, zip, token);
            success = true;
        }
        finally { finish(Current() ? success : null); }
    }
}
