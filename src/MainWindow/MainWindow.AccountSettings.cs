namespace LauncherVI;

public sealed partial class MainWindow
{
    private readonly AccountPreferences _preferences = new();

    private void AccountPreferencesLoadRequested(object? sender, EventArgs args)
    {
        if (_account is null || LauncherOnlineStatus.AccountsDisabled)
        {
            PreferencesPane.SetAccountPreferences(null);
            return;
        }
        RequestPreferences(null, background: false);
    }

    private void AccountPreferencesSaveRequested(object? sender, LauncherAccountPreferenceSelection selection) =>
        RequestPreferences(selection, background: false);

    private void RefreshAccountPreferences(bool force) => RequestPreferences(null, background: true, force);

    private void RequestPreferences(LauncherAccountPreferenceSelection? selection, bool background, bool force = false)
    {
        if (_closed || _account is null) return;
        long uid = _account.Uid;
        _ = _modules.Account.RunAsync("account.preferences.request", () => _preferences.RequestAsync(
            selection, background, force, PreferencesPane.IsOpen,
            () => !_closed && _account?.Uid == uid && LauncherAccountClient.CurrentSession.Uid == uid,
            () => PreferencesPane.SetAccountPreferencesSaving(true,
                _text.Get(selection is null ? "accountPreferenceLoading" : "accountPreferenceSaving")),
            saved =>
            {
                _account = _account! with { DanmakuStyle = saved.DanmakuStyle };
                _wornRankTags = saved.Preferences.RankTags;
                UpdateAccountDisplay();
            },
            result => ApplyAccountPreferences(result, !background || !PreferencesPane.AccountPreferencesDirty,
                selection is null ? null : _text.Get("accountPreferenceSaved")),
            failure =>
            {
                string? status = failure switch
                {
                    AccountPreferences.Failure.Load => _text.Get("accountPreferenceUnavailable"),
                    AccountPreferences.Failure.Save => _text.Get("accountPreferenceSaveFailed"),
                    _ => null,
                };
                if (selection is null) PreferencesPane.SetAccountPreferences(null, status);
                else PreferencesPane.SetAccountPreferencesSaving(false, status);
            },
            failed => _modules.Account.RunAsync("account.preferences.renew", () => HandlePluginAuthRejectedAsync(failed, _modules.Token)),
            () => RefreshAccountPreferences(force: true), _modules.Token));
    }

    /// <summary>
    /// 把一份偏好落到界面：弹幕样式、昵称旁的徽章、设置页的控件。
    /// <paramref name="pushToPane"/> 为假时只更新主窗口，不动玩家正在编辑的那张卡。
    /// </summary>
    private void ApplyAccountPreferences(LauncherAccountPreferencesResponse result, bool pushToPane, string? status = null)
    {
        if (_account is null) return;

        // RankTags = 账号**拥有**的（用于设置页列可选）；装备的那几个单独记在 _wornRankTags。
        // null 表示站点自动档 —— 别拿它去覆盖装备列表，否则界面会把全部称号都挂上。
        LauncherDanmakuStyle? style = LauncherAccountClient.StyleFromPreferences(result);
        _account = _account with
        {
            RankTags = result.RankTags,
            DanmakuStyle = style ?? _account.DanmakuStyle,
        };
        _wornRankTags = result.Preferences.RankTags;
        RefreshNicknameRankBadges();
        RefreshDanmakuBrushes();
        PreferencesPane.SetAccountDanmakuStyle(_account.DanmakuStyle);
        if (pushToPane)
            PreferencesPane.SetAccountPreferences(result, status);
    }
}
