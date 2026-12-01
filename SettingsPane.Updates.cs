using Microsoft.UI.Xaml;
using LauncherVI.Updates;

namespace LauncherVI;

public sealed partial class SettingsPane
{
    internal void SetUpdateSnapshot(UpdateUiSnapshot snapshot, Func<string, string> text)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(text);

        _updateStatus = text(snapshot.StatusKey);
        _updateStateSet = true;
        _updateSourceConfigured = snapshot.SourceConfigured;
        _availableVersion = string.IsNullOrWhiteSpace(snapshot.Version) ? null : snapshot.Version.Trim();
        _updateWorking = snapshot.IsWorking;
        _updateProgress = snapshot.ProgressPercent;
        _canInstallUpdate = snapshot.CanInstall;

        if (UpdateStatusValue is null)
            return;

        UpdateStatusValue.Text = _updateStatus;
        UpdateSourceValue.Text = text(snapshot.SourceConfigured ? "updateSourceConfigured" : "updateSourceNotConfigured");
        UpdateAvailableValue.Text = _availableVersion is null
            ? string.Empty
            : string.Format(text("updateAvailableFormat"), _availableVersion);
        UpdateAvailableValue.Visibility = _availableVersion is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateProgressRing.IsActive = _updateWorking;
        UpdateProgressRing.Visibility = _updateWorking ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgressBar.Visibility = _updateProgress is null ? Visibility.Collapsed : Visibility.Visible;
        if (_updateProgress is { } progress)
            UpdateProgressBar.Value = progress;
        InstallUpdateButton.Visibility = _canInstallUpdate ? Visibility.Visible : Visibility.Collapsed;
        InstallUpdateButton.IsEnabled = _canInstallUpdate && !_updateWorking;
        CheckUpdatesButton.IsEnabled = !_updateWorking;
        UpdateNoteText.Text = text("updateSafetyNote");
    }
}
