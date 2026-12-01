namespace LauncherVI.Updates;

public enum UpdateUiActivity
{
    NotConfigured,
    Idle,
    Checking,
    Downloading,
    StartingHelper,
    UpToDate,
    Available,
    Failed
}

public sealed record UpdateUiSnapshot(
    UpdateUiActivity Activity,
    string? Version = null,
    double? Progress = null,
    bool IsWorking = false,
    bool CanInstall = false,
    bool SourceConfigured = false)
{
    public double? ProgressPercent => Progress is { } value && double.IsFinite(value)
        ? Math.Clamp(value, 0, 100)
        : null;

    public string StatusKey => Activity switch
    {
        UpdateUiActivity.NotConfigured => "updateSourceNotConfigured",
        UpdateUiActivity.Idle => "updateIdle",
        UpdateUiActivity.Checking => "updateChecking",
        UpdateUiActivity.Downloading => "updateDownloading",
        UpdateUiActivity.StartingHelper => "updateStartingHelper",
        UpdateUiActivity.UpToDate => "updateLatest",
        UpdateUiActivity.Available => "updateAvailable",
        UpdateUiActivity.Failed => "updateFailed",
        _ => "updateFailed"
    };
}
