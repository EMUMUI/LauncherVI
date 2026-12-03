using System.Net.Http;
using LauncherVI.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace LauncherVI;

/// <summary>
/// 关于页的「创作者 / 贡献者」板块：名单来自 GitHub contributors，头像与资料名取各账号资料。
/// 名单由 <see cref="LauncherContributors"/> 按天缓存，这里只负责画出来，且每次运行只拉一次。
/// </summary>
public sealed partial class SettingsPane
{
    private bool _aboutPeopleStarted;

    /// <summary>关于页第一次显示时调用；重复调用不会重复拉取。</summary>
    internal void RefreshAboutPeople()
    {
        if (_aboutPeopleStarted)
            return;

        _aboutPeopleStarted = true;
        _ = LoadAboutPeopleAsync();
    }

    private async Task LoadAboutPeopleAsync()
    {
        try
        {
            ShowAboutPeopleState(_text("aboutPeopleLoading"));
            var (people, _) = await LauncherContributors
                .LoadAsync(LauncherHttpAccess.Client, CancellationToken.None)
                .ConfigureAwait(true);

            AboutPeopleHost.Children.Clear();
            if (people.Count == 0)
            {
                ShowAboutPeopleState(_text("aboutPeopleEmpty"));
                return;
            }

            var creators = people.Where(person => person.IsCreator).ToList();
            var contributors = people.Where(person => !person.IsCreator).Take(30).ToList();

            if (creators.Count > 0)
            {
                AboutPeopleHost.Children.Add(SectionHeading(_text("aboutCreatorsHeading")));
                var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                foreach (var creator in creators)
                    strip.Children.Add(await PersonCardAsync(creator, large: true).ConfigureAwait(true));
                AboutPeopleHost.Children.Add(strip);
            }

            AboutPeopleHost.Children.Add(SectionHeading(_text("aboutContributorsHeading")));
            if (contributors.Count == 0)
            {
                AboutPeopleHost.Children.Add(new TextBlock
                {
                    Text = _text("aboutContributorsEmpty"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = BrushOf("MutedBrush"),
                });
            }
            else
            {
                var list = new StackPanel { Spacing = 6 };
                foreach (var person in contributors)
                    list.Children.Add(await PersonCardAsync(person, large: false).ConfigureAwait(true));
                AboutPeopleHost.Children.Add(list);
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
                                          or OperationCanceledException or TaskCanceledException or KeyNotFoundException)
        {
            LauncherLog.Write("about", $"贡献者板块加载失败：{error.Message}");
            if (true)
                ShowAboutPeopleState(_text("aboutPeopleEmpty"));
        }
    }

    private void ShowAboutPeopleState(string text)
    {
        AboutPeopleHost.Children.Clear();
        AboutPeopleHost.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = BrushOf("MutedBrush"),
        });
    }

    /// <summary>
    /// 取调色板刷子：先看页面资源，再回退到 App 级资源。
    /// 直接写 <c>Resources["MutedBrush"]</c> 在代码里是页面级索引器，取不到 App 级那支会抛异常。
    /// </summary>
    /// <summary>设置页统一的卡片样式（先页面资源，再 App 资源；都没有就给个空样式）。</summary>
    private static Style? CardStyle()
    {
        if (Application.Current.Resources.TryGetValue("AppearanceCardStyle", out object? value) && value is Style style)
            return style;
        return null;
    }
    private static Brush BrushOf(string key)
    {
        if (Application.Current.Resources.TryGetValue(key, out object? value) && value is Brush brush)
            return brush;
        return new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }
    private TextBlock SectionHeading(string text) => new()
    {
        Text = text,
        FontSize = 13,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = BrushOf("TitleBrush"),
        Margin = new Thickness(0, 6, 0, 0),
    };

    /// <summary>一个人：头像 + 资料名 + GitHub 登录名（描述取 GitHub 名，取不到就退回登录名）。</summary>
    private async Task<Border> PersonCardAsync(LauncherContributor person, bool large)
    {
        double size = large ? 40 : 28;
        var picture = new PersonPicture
        {
            Width = size,
            Height = size,
            DisplayName = person.DisplayName,
            VerticalAlignment = VerticalAlignment.Center,
        };

        string avatar = await LauncherContributors
            .AvatarPathAsync(LauncherHttpAccess.Client, person, CancellationToken.None)
            .ConfigureAwait(true);
        if (avatar.Length > 0)
        {
            try
            {
                picture.ProfilePicture = new BitmapImage(new Uri(avatar));
            }
            catch (Exception error) when (error is UriFormatException or ArgumentException)
            {
                // 头像坏了就留首字母。
            }
        }

        var names = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock
        {
            Text = person.DisplayName,
            FontSize = large ? 13 : 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = BrushOf("TitleBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (!string.Equals(person.DisplayName, person.Login, StringComparison.Ordinal))
        {
            names.Children.Add(new TextBlock
            {
                Text = "@" + person.Login,
                FontSize = 11,
                Foreground = BrushOf("MutedBrush"),
            });
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(picture);
        row.Children.Add(names);

        var card = new Border
        {
            Style = CardStyle(),
            Padding = new Thickness(large ? 14 : 10, large ? 12 : 8, large ? 14 : 10, large ? 12 : 8),
            Child = row,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(card, "Contributor_" + person.Login);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, person.DisplayName);
        return card;
    }
}
