namespace LauncherVI.Engine;

internal static partial class LauncherAuth
{
    private static partial string? TokenProvider() => LauncherAccountClient.CurrentAccessToken;
}
