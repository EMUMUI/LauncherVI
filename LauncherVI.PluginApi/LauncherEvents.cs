namespace LauncherVI.Plugins;

/// <summary>Launcher-level changes a plugin may want to follow.</summary>
public interface ILauncherEvents
{
    /// <summary>Raised after the UI language changed. Handlers run on the UI thread.</summary>
    event EventHandler<LanguageChangedEventArgs>? LanguageChanged;

    /// <summary>Raised after the player picked a different repository.</summary>
    event EventHandler<RepositoryChangedEventArgs>? RepositoryChanged;
}

public sealed class LanguageChangedEventArgs : EventArgs
{
    public LanguageChangedEventArgs(string language) => Language = language;

    public string Language { get; }
}

public sealed class RepositoryChangedEventArgs : EventArgs
{
    public RepositoryChangedEventArgs(string repositoryId, string repositoryName)
    {
        RepositoryId = repositoryId;
        RepositoryName = repositoryName;
    }

    public string RepositoryId { get; }

    public string RepositoryName { get; }
}
