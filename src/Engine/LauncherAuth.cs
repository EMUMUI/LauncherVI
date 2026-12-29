namespace LauncherVI.Engine;

/// <summary>只读登录状态。账号模块负责提供当前会话，调用方不能改写来源。</summary>
internal static partial class LauncherAuth
{
    private static partial string? TokenProvider();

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
