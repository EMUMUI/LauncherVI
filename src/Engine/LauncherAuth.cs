namespace LauncherVI.Engine;

/// <summary>
/// 账号令牌的唯一入口。
/// 登录系统接入前令牌恒为 null，下载与额度都按游客算；接入后只需要在
/// <see cref="TokenProvider"/> 里返回 Bearer 令牌，下载鉴权与额度提示会自动跟着走。
/// </summary>
internal static class LauncherAuth
{
    /// <summary>由账号模块在登录成功后写入；未登录时返回 null。</summary>
    internal static Func<string?> TokenProvider { get; set; } = static () => null;

    /// <summary>当前访问令牌；空 = 游客身份。</summary>
    internal static string? AccessToken
    {
        get
        {
            try
            {
                string? token = TokenProvider();
                return string.IsNullOrWhiteSpace(token) ? null : token;
            }
            catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException)
            {
                return null;
            }
        }
    }

    /// <summary>是否已经用账号身份（有令牌）。</summary>
    internal static bool IsSignedIn => AccessToken is not null;
}
