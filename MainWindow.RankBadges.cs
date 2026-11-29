using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LauncherVI;

public sealed partial class MainWindow
{
    private LauncherRankBadgeData[] _nicknameRankBadges = [];

    private bool RefreshNicknameRankBadges()
    {
        string[] ranks = RankIds.Where(id => _account?.RankTags.Contains(id, StringComparer.Ordinal) == true).ToArray();
        var badges = LauncherRankBadgeData.Create(ranks, _text.Get, _account?.DanmakuStyle?.Id, _highContrast, _reduceMotion);
        if (_nicknameRankBadges.SequenceEqual(badges)) return false;

        _nicknameRankBadges = badges;
        NicknameBadgesPanel.ItemsSource = badges;
        NicknameBadgesPanel.Visibility = badges.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        PreferencesPane.SetWornRankBadges(badges);
        FitNicknameColumn(GreetingPanel.ActualWidth);
        return true;
    }

    private void GreetingPanel_SizeChanged(object sender, SizeChangedEventArgs args) => FitNicknameColumn(args.NewSize.Width);

    private void FitNicknameColumn(double availableWidth)
    {
        if (availableWidth <= 0) return;

        bool compact = availableWidth < 330;
        bool hasBadges = _nicknameRankBadges.Length > 0;
        // Keep long runs of badges from raising the whole greeting into the hero area.
        double unit = _text.Language == "en" ? 90 : 42;
        double badgeRoom = Math.Min(3, _nicknameRankBadges.Length) * unit;
        bool stack = hasBadges && availableWidth < 166 + badgeRoom;
        GreetingText.FontSize = compact ? 31 : 36;
        NicknameText.FontSize = compact ? 37 : 44;

        // Leave room for at least a full badge next to the name. At very
        // narrow widths, wrap the whole group to the next line instead.
        Grid.SetColumnSpan(NicknameText, !hasBadges || stack ? 2 : 1);
        Grid.SetRow(NicknameBadgesPanel, stack ? 1 : 0);
        Grid.SetColumn(NicknameBadgesPanel, stack ? 0 : 1);
        Grid.SetColumnSpan(NicknameBadgesPanel, stack ? 2 : 1);
        var max = hasBadges && !stack
            ? availableWidth - badgeRoom - GreetingIdentity.ColumnSpacing
            : double.PositiveInfinity;
        if (NicknameColumn.MaxWidth != max) NicknameColumn.MaxWidth = max;
    }
}
