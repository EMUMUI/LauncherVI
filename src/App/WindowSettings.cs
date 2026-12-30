using LauncherVI.Engine;

namespace LauncherVI;

// Read the current document on demand. A settings commit can replace the instance.
internal sealed record WindowSettings(Func<LauncherSettings> Read, Func<bool> Save, Func<LauncherSettings> Reload,
    Func<Func<LauncherSettings, bool>, Action<LauncherSettings, LauncherSettings>, bool> TryCommit,
    Func<LauncherSettings, bool, bool> PersistSaveSelection, Func<string?> ReadDiskRevision)
{
    internal GameSettingsSession Game { get; } = new();

    internal bool SetSlotNote(LauncherSettings owner, string key, string? previous, string note) =>
        LauncherSettingsChanges.SetSlotNote(owner, key, previous, note);
    internal bool SetReservedSlots(LauncherSettings owner, string scope, int previous, int mask) =>
        LauncherSettingsChanges.SetReservedSlots(owner, scope, previous, mask);

    internal LaunchProfileChanges Profiles => new(TryCommit);
    internal LauncherSettings Current => Read();

    // Apply only deterministic field edits. The live document changes after persistence.
    internal bool Edit(Action<LauncherSettings> apply) =>
        TryCommit(draft => { apply(draft); return true; }, (live, _) => apply(live));

    internal bool SaveWelcome()
    {
        var expected = Current;
        return TryCommit(draft =>
        {
            if (!ReferenceEquals(expected, Current)) return false;
            draft.WelcomeSeen.UnionWith(expected.WelcomeSeen);
            draft.WelcomePending = expected.WelcomePending;
            return true;
        }, static (_, _) => { });
    }
}
