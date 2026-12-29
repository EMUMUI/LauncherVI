namespace LauncherVI.Engine;

internal static partial class LauncherAuth
{
    internal static string? TestToken { get; set; }
    private static partial string? TokenProvider() => TestToken;
}
