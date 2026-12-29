using LauncherVI.Engine;
using System.Net;
using System.Net.Http;

namespace LauncherVI;

// Requests are started on the window dispatcher. A newer explicit edit supersedes an older GET.
internal sealed class AccountPreferences
{
    private readonly PreferenceRequests _requests = new();

    internal async Task RequestAsync(LauncherAccountPreferenceSelection? selection, bool background, bool force,
        bool open, Func<bool> visible, Action starting, Action<LauncherPreferenceSaveResponse> saved,
        Action<LauncherAccountPreferencesResponse> apply, Action failed, Func<string, Task> rejected,
        Action refresh, CancellationToken token)
    {
        if (token.IsCancellationRequested || LauncherOnlineStatus.AccountsDisabled ||
            background && (LauncherOnlineStatus.ManualOffline || !LauncherAccountClient.CanEditPreferences)) return;

        var session = LauncherAccountClient.CurrentSession;
        var request = _requests.Begin(background, force, open);
        if (request is null) return;
        bool Current() => !token.IsCancellationRequested && visible() && _requests.Current(request) &&
            !LauncherOnlineStatus.AccountsDisabled && session.SameLogin(LauncherAccountClient.CurrentSession);
        try
        {
            if (!background) starting();
            if (selection is not null)
            {
                var result = await LauncherAccountClient.SavePreferencesAsync(selection.Color, selection.RankTags, token);
                if (!Current()) return;
                saved(result);
            }
            var response = await LauncherAccountClient.GetPreferencesAsync(token);
            if (!Current()) return;
            _requests.MarkFetched();
            apply(response);
        }
        catch (HttpRequestException error) when (background && error.StatusCode == HttpStatusCode.Unauthorized)
        {
            if (Current() && session.Token is { } value && ReferenceEquals(session, LauncherAccountClient.CurrentSession))
                await rejected(value);
        }
        catch (Exception error)
        {
            if (!background && Current()) failed();
            if (error is not OperationCanceledException)
                LauncherLog.Write("account", $"账号偏好请求失败：{error.GetType().Name}");
        }
        finally
        {
            if (_requests.End(request) && !token.IsCancellationRequested) refresh();
        }
    }
}
