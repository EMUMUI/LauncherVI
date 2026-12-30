using System.IO;
using LauncherVI.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace LauncherVI;

public sealed partial class MainWindow
{
    private readonly GraphicsReview _graphicsReview = new();

    private void AddRecommendationActions(StackPanel content, ScoutFpsQuery query, ScoutFpsEstimate estimate)
    {
        var status = DbText("", 13, wrap: true);
        status.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(status, "ScoutGraphicsStatus");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        bool installed = SelectedGraphicsPort(query.Repo) is not null;
        if (!installed)
        {
            content.Children.Add(DbText(Db("ChooseBuildFirst"), 13, muted: true, wrap: true));
            content.Children.Add(RecommendationButton("BrowseRepo", "ScoutEstimateBrowse", () =>
                _ = _modules.Repository.RunAsync("ShowRecommendedRepository", () => ShowRecommendedRepositoryAsync(query.Repo))));
            return;
        }
        if (estimate.Recommendation is not { } advice || advice.TargetFps != query.TargetFps) return;
        if (!ScoutRecommendations.SameGpu(query.Gpu, _localGpu))
        {
            content.Children.Add(DbText(Db("LocalGpuRequired"), 13, muted: true, wrap: true));
            return;
        }
        var buttons = DbGrid(1, 1);
        DbPlace(buttons, RecommendationButton("ReviewGraphics", "ScoutGraphicsApply",
            () => _ = _modules.GameLaunch.RunAsync("Review", () => ReviewAsync(false))), 0);
        DbPlace(buttons, RecommendationButton("TryGraphics", "ScoutGraphicsTrial",
            () => _ = _modules.GameLaunch.RunAsync("Review", () => ReviewAsync(true))), 1);
        content.Children.Add(buttons);
        content.Children.Add(status);

        bool Current() => !_closed && !_exitRequested && _visiblePage == ShellPage.Launch && _scoutSection == ScoutSection.Estimate &&
            _estimateQuery == query && ReferenceEquals(estimate, _estimateResult) && content.IsLoaded;

        void Report(string key)
        {
            if (!Current()) return;
            status.Text = Db(key);
            status.Visibility = Visibility.Visible;
        }

        async Task ReviewAsync(bool trial)
        {
            if (!Current() || Root.XamlRoot is not { } root) return;
            var owner = _settingsSession.Current;
            var token = _modules.GameLaunch.Token;
            bool Valid() => Current() && owner == _settingsSession.Current;
            Task<GraphicsPreview?> Preview() => RecommendedGraphics.PreviewAsync(
                () => SelectedGraphicsPort(query.Repo), () => ActiveRepositoryCatalog, owner, advice, trial,
                _text.Language, Db("On"), Db("Off"), Db("Auto"), token);
            async Task<bool> Confirm(GraphicsPreview preview)
            {
                string title = Db(trial ? "TrialTitle" : "SaveTitle");
                string detail = $"{RepositoryColors.Label(preview.Repo)}   {preview.Version}\n\n" +
                    string.Join("\n", preview.Lines) + "\n\n" + Db(trial ? "TrialNotice" : "SaveNotice");
                var theme = LauncherDialogTheme.FromPalette(GetShellPalette(),
                    _appearance.WindowStyle == AppearanceWindowStyle.Windows11);
                var dialog = LauncherDialog.Create(root, theme, title, LauncherDialog.Scroll(LauncherDialog.Text(detail, theme)),
                    primaryButtonText: Db(trial ? "TrialStart" : "GraphicsSave"), closeButtonText: _text.Get("cancel"),
                    defaultButton: ContentDialogButton.Close);
                var confirmed = await LauncherDialog.TryShowSerializedAsync(dialog, "graphics", Valid);
                return confirmed == ContentDialogResult.Primary;
            }
            try
            {
                status.Visibility = Visibility.Collapsed;
                var result = await _graphicsReview.RunAsync(trial, _portOperation, Valid,
                    () => ShaderCacheInUse() || _settingsSession.Game.IsRunning, Preview, Confirm,
                    preview => RecommendedGraphics.Save(_settingsSession.Profiles, _settingsSession.Read, preview), RunWithTrialSettingsAsync, token);
                if (!Valid() || result is null) return;
                if (result == "GraphicsSaved") UpdateLaunchHint();
                Report(result);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
                NotSupportedException or InvalidOperationException or System.Text.Json.JsonException or
                System.Runtime.InteropServices.COMException)
            {
                Report("GraphicsFailed");
            }
        }
    }

    private InstalledPort? SelectedGraphicsPort(string repo)
    {
        var ui = _settingsSession.Current.Ui;
        if (repo == CustomRepositoryId || SelectedRepository is not { Length: > 0 } current ||
            !SameId(current, repo) || !SameId(ui.SelectedRepo, current) ||
            _settingsSession.Current.FindInstalled(current) is not { Version.Length: > 0, PortDir.Length: > 0 } installed ||
            !SameId(installed.Repo, current) || !SameId(installed.Version, RepositoryPickerPanel.SelectedVersion) ||
            (ui.SelectedVersion.Length > 0 && !SameId(installed.Version, ui.SelectedVersion))) return null;
        return installed;
    }
}
