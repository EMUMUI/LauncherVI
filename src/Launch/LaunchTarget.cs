using LauncherVI.Engine;

namespace LauncherVI;

internal readonly record struct LaunchTarget(string Repo, string Version, string Directory, string Executable,
    string DeployedAt, string Commit)
{
    internal static LaunchTarget From(InstalledPort port) =>
        new(port.Repo, port.Version, port.PortDir, port.Exe, port.DeployedAt, port.BuildCommit);

    internal bool Matches(InstalledPort? port) => port != null && this == From(port);
}
