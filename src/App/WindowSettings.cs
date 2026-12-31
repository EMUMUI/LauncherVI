using LauncherVI.Engine;

namespace LauncherVI;

// Read the current document on demand. A settings commit can replace the instance.
internal sealed record WindowSettings(Func<LauncherSettings> Read, Func<bool> Save, Func<LauncherSettings> Reload,
    Func<Func<LauncherSettings, bool>, Action<LauncherSettings, LauncherSettings>, bool> TryCommit,
    Func<LauncherSettings, bool, bool> PersistSaveSelection, Func<string?> ReadDiskRevision)
{
    internal GameSettingsSession Game { get; } = new();

    internal bool SkipModVersion(string id, string version) =>
        Edit(settings => settings.Updates.SkippedModVersions[id] = version);

    internal bool SetSlotNote(LauncherSettings owner, string key, string? previous, string note) =>
        EditSlot(owner, key, settings => settings.Saves.LocalSlotNotes, previous, note, note.Length == 0);

    internal bool SetReservedSlots(LauncherSettings owner, string scope, int previous, int mask) =>
        EditSlot(owner, scope, settings => settings.Saves.ReservedManualSlots, previous, mask, mask == 0);

    private bool EditSlot<T>(LauncherSettings owner, string key, Func<LauncherSettings, Dictionary<string, T>> values,
        T? previous, T value, bool clear)
    {
        bool Matches(LauncherSettings settings) =>
            EqualityComparer<T>.Default.Equals(values(settings).GetValueOrDefault(key), previous);
        void Apply(LauncherSettings settings)
        {
            if (clear) values(settings).Remove(key);
            else values(settings)[key] = value;
        }
        return TryCommit(draft =>
        {
            if (!ReferenceEquals(owner, Current) || !Matches(owner) || !Matches(draft)) return false;
            Apply(draft);
            return true;
        }, (live, _) => Apply(live));
    }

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
