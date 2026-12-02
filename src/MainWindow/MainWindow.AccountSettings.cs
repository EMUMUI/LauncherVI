using System.Net.Http;
using System.Text.Json;

namespace LauncherVI;

public sealed partial class MainWindow
{
    private async void AccountPreferencesLoadRequested(object? sender, EventArgs args)
    {
        if (_account is null) return;
        long accountUid = _account.Uid;
        PreferencesPane.SetAccountPreferencesSaving(true, _text.Get("accountPreferenceLoading"));
        try
        {
            var result = await LauncherAccountClient.GetPreferencesAsync(CancellationToken.None);
            if (_closed || _account?.Uid != accountUid) return;
            _account = _account with { RankTags = result.Preferences.RankTags ?? result.RankTags };
            UpdateAccountDisplay();
            PreferencesPane.SetAccountPreferences(result);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidDataException or LauncherAuthorizationUnavailableException)
        {
            if (!_closed) PreferencesPane.SetAccountPreferences(null, _text.Get("accountPreferenceUnavailable"));
        }
    }

    private async void AccountPreferencesSaveRequested(object? sender, LauncherAccountPreferenceSelection selection)
    {
        if (_closed || _account is null) return;
        long accountUid = _account.Uid;
        PreferencesPane.SetAccountPreferencesSaving(true, _text.Get("accountPreferenceSaving"));
        try
        {
            var saved = await LauncherAccountClient.SavePreferencesAsync(selection.Color, selection.RankTags, CancellationToken.None);
            if (_closed || _account?.Uid != accountUid) return;
            _account = _account with
            {
                DanmakuStyle = saved.DanmakuStyle,
                RankTags = saved.Preferences.RankTags ?? _account.RankTags,
            };
            UpdateAccountDisplay();
            ApplyAppearance();
            PreferencesPane.SetAccountDanmakuStyle(saved.DanmakuStyle);
            var result = await LauncherAccountClient.GetPreferencesAsync(CancellationToken.None);
            if (!_closed && _account?.Uid == accountUid) PreferencesPane.SetAccountPreferences(result, _text.Get("accountPreferenceSaved"));
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidDataException or LauncherAuthorizationUnavailableException)
        {
            if (!_closed) PreferencesPane.SetAccountPreferencesSaving(false, _text.Get("accountPreferenceSaveFailed"));
        }
    }

    private void AccountPreferencesSignedOut()
    {
        _ = LauncherAccountClient.RevokeAsync();
    }
}
