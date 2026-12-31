using LauncherVI.Engine;

namespace LauncherVI;

internal sealed class ManualPrecompile(WindowSettings access, LauncherSettings owner, InstalledPort port)
{
    private readonly LaunchTarget _target = LaunchTarget.From(port);
    private readonly bool _registered = owner.FindInstalled(port.Repo) != null;

    internal bool Commit(Action<LauncherSettings> record)
    {
        string repo = _target.Repo;
        bool Matches(LauncherSettings settings) => _registered
            ? _target.Matches(settings.FindInstalled(repo))
            : settings.FindInstalled(repo) == null;
        return access.TryCommit(draft =>
        {
            if (!ReferenceEquals(owner, access.Current) || !_target.Matches(port) ||
                !Matches(owner) || !Matches(draft)) return false;
            record(draft);
            return draft.Precompile.Compiled.ContainsKey(repo);
        }, (live, saved) =>
        {
            live.Precompile.Compiled[repo] = saved.Precompile.Compiled[repo];
            if (saved.Precompile.PipelineWarm.TryGetValue(repo, out var warm))
                live.Precompile.PipelineWarm[repo] = warm;
            live.Stats.LastPrecompileAt = saved.Stats.LastPrecompileAt;
        });
    }
}
