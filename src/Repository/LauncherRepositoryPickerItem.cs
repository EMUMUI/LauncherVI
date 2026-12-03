using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace LauncherVI;

/// <summary>
/// 仓库面板的一行数据（仓库页 = 一个仓库，构建日期页 = 一个版本）。
/// 面板用 <see cref="ListView"/> 承载它，键盘导航交给平台，所以这里只负责"这一行长什么样"，
/// 以及给读屏用的名字和 AutomationId。
/// </summary>
internal sealed class LauncherRepositoryPickerItem
{
    /// <summary>仓库页是 <c>owner/name</c>，构建日期页是 <c>owner/name|版本</c>。</summary>
    internal string Key { get; init; } = string.Empty;

    internal string Repo { get; init; } = string.Empty;
    internal string Version { get; init; } = string.Empty;
    internal string Title { get; init; } = string.Empty;
    internal string Summary { get; init; } = string.Empty;
    internal string Status { get; init; } = string.Empty;
    internal Brush? StatusBrush { get; init; }
    internal Brush? StatusBackground { get; init; }

    /// <summary>行内圆角：跟随启动器的圆角 / 直角设置。</summary>
    internal CornerRadius ChipCornerRadius { get; init; }
    internal CornerRadius IconCornerRadius { get; init; }
    internal string Brands { get; init; } = string.Empty;
    internal ImageSource? Icon { get; init; }
    internal string IconPath { get; init; } = string.Empty;
    internal bool Installed { get; init; }
    internal bool Deployable { get; init; }

    internal Visibility IconVisibility => Icon is null ? Visibility.Collapsed : Visibility.Visible;
    internal Visibility FallbackVisibility => Icon is null ? Visibility.Visible : Visibility.Collapsed;
    internal Visibility BrandsVisibility => Brands.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>读屏念这一行时用的完整描述：标题、仓库、状态、显卡标签。</summary>
    internal string AutomationName => Brands.Length == 0
        ? $"{Title} · {Repo} · {Status}"
        : $"{Title} · {Repo} · {Status} · {Brands}";

    /// <summary>稳定 AutomationId：只留字母数字，其余统一变成 <c>-</c>。</summary>
    internal string AutomationId
    {
        get
        {
            var builder = new System.Text.StringBuilder("RepositoryRow_", Key.Length + 14);
            foreach (char character in Key)
                builder.Append(char.IsLetterOrDigit(character) ? character : '-');
            return builder.ToString();
        }
    }
}
