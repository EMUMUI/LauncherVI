using System.Globalization;
using System.IO;
using LauncherVI.Engine;

namespace LauncherVI;

public sealed partial class MainWindow
{
    /// <summary>
    /// Dashboard cards built from the cached catalogue when the site is
    /// unreachable. The catalogue is already on disk (bundled seed + last good
    /// fetch), so an offline launcher still shows real projects and news instead
    /// of empty placeholders.
    /// </summary>
    /// <param name="stale">
    /// Whether the cached copy is demonstrably old. A failed request says nothing about
    /// the archive's age, so the badge comes from <see cref="IsDashboardDataStale"/>.
    /// </param>
    private LauncherDashboardCardsSnapshot? OfflineDashboardSnapshot(bool stale)
    {
        try
        {
            var catalog = _repositories.Local();
            var projects = catalog.Projects();
            if (projects.Count == 0)
                return null;

            var summary = catalog.Summary();
            var timeline = catalog.News(24, 30)
                .Select(item => new LauncherDashboardEvent(
                    string.IsNullOrWhiteSpace(item.Title) ? item.KindLabel : item.Title,
                    string.IsNullOrWhiteSpace(item.DateLabel) ? null : item.DateLabel,
                    string.IsNullOrWhiteSpace(item.Url) ? null : item.Url))
                .ToArray();
            var cards = projects
                .Take(400)
                .Select(project => new LauncherDashboardProject(
                    project.Repo,
                    string.IsNullOrWhiteSpace(project.Title) ? project.Repo : project.Title,
                    project.Installed ? project.InstalledVersion : null,
                    string.IsNullOrWhiteSpace(project.StatusLabel) ? project.Status : project.StatusLabel))
                .ToArray();

            int activeThisWeek = projects.Count(project => project.DaysSincePush is >= 0 and <= 7);
            string detail = string.Format(CultureInfo.CurrentCulture, _text.Get("dashboardOfflineSummary"),
                summary.Total, summary.Deployable, summary.Installed);
            return new LauncherDashboardCardsSnapshot(
                IsStale: stale,
                ProgressScore: null,
                FurthestMilestone: detail,
                RankedCount: summary.Total,
                Timeline: timeline,
                ProjectCount: summary.Total,
                ActiveThisWeek: activeThisWeek,
                Projects: cards);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                                          or System.Text.Json.JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Decides whether the "website data may be stale" badge has evidence behind it.
    /// The offline cards are rebuilt from the on-disk archive, so what matters is how
    /// old that document is — its own <c>generatedAt</c> — not the fact that a request
    /// failed. A transient timeout on a two-minute-old archive therefore stays unlabelled.
    /// </summary>
    private bool IsDashboardDataStale()
    {
        try
        {
            return LauncherDashboardFreshness.IsStale(_repositories.Local().GeneratedAt, _settingsSession.Current.Cloud.ManifestTtlMinutes);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                                          or FormatException or InvalidOperationException)
        {
            return true;
        }
    }
}
