using System.Reflection;

namespace LauncherVI;

internal static class LauncherBuildInfo
{
    internal static string Version { get; } =
        typeof(LauncherBuildInfo).Assembly.GetName().Version?.ToString(4) ?? "0.0.0.0";

    internal static string DisplayVersion { get; } =
        typeof(LauncherBuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        is { Length: > 0 } informationalVersion
            ? informationalVersion
            : Version;
}
