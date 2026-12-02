using System.Globalization;
using System.IO;
using LauncherVI.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace LauncherVI;

/// <summary>
/// The repository chooser overlay. It replaces the stock ComboBox drop-down with a
/// sheet that lists the deployable projects' icon, name, archive summary and GPU
/// brand tags, with search plus NVIDIA / AMD / Intel brand chips on top.
/// Rows come from the vi.ramirinko.top engineering archive joined with the adapter
/// registry, so the list works offline too; only repos the adapter catalogue can
/// actually deploy are listed.
/// </summary>
public sealed partial class LauncherRepositoryPickerPanel : UserControl
{
    internal sealed record PickerItem(
        string Repo,
        string Title,
        string Summary,
        string IconPath,
        bool Installed,
        bool Deployable,
        bool Buildable,
        int Stars,
        string Version,
        IReadOnlyList<string> Brands);

    private readonly List<PickerItem> _items = [];
    private readonly Dictionary<string, ToggleButton> _brandButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _brands = new(StringComparer.OrdinalIgnoreCase);
    private LauncherText _text = null!;
    private bool _rebuilding;
    private Brush _surfaceBrush = null!;
    private Brush _lineBrush = null!;
    private Brush _textBrush = null!;
    private Brush _mutedBrush = null!;
    private Brush _accentBrush = null!;
    private Brush _accentSoftBrush = null!;

    internal event EventHandler<string>? RepositoryChosen;
    internal event EventHandler? Dismissed;

    public LauncherRepositoryPickerPanel()
    {
        InitializeComponent();
        ReadPalette();
        BuildBrandFilters();
        LoadSavedBrands();
    }

    internal string SelectedRepo { get; private set; } = string.Empty;

    internal void ApplyLocalization(LauncherText text)
    {
        _text = text;
        SearchBox.PlaceholderText = _text.Get("repositoryPickerSearch");
        AutomationProperties.SetName(SearchBox, SearchBox.PlaceholderText);
        BrandFilterLabel.Text = GetText("repositoryPickerFilterGpu", "显卡品牌");
        AutomationProperties.SetName(BrandFilterPanel, BrandFilterLabel.Text);
        RebuildRows();
    }

    internal void ApplyPalette(Brush surface, Brush line, Brush text, Brush muted, Brush accent, Brush accentSoft)
    {
        _surfaceBrush = surface;
        _lineBrush = line;
        _textBrush = text;
        _mutedBrush = muted;
        _accentBrush = accent;
        _accentSoftBrush = accentSoft;
        Resources["PanelSurfaceBrush"] = surface;
        Resources["PanelLineBrush"] = line;
        Resources["PanelTextBrush"] = text;
        Resources["PanelMutedBrush"] = muted;
        Resources["PanelAccentBrush"] = accent;
        Resources["PanelAccentSoftBrush"] = accentSoft;

        // XAML 里的 {StaticResource} 只在加载时解析一次，改资源字典不会重画已有属性，
        // 所以外壳按钮和面板都要在这里把画刷真正写到元素上。
        Sheet.Background = surface;
        Sheet.BorderBrush = line;
        SearchBox.Background = surface;
        SearchBox.BorderBrush = line;
        SearchBox.Foreground = text;
        SummaryText.Foreground = muted;
        UpdatedText.Foreground = muted;
        BrandFilterLabel.Foreground = muted;
        foreach (var brandButton in _brandButtons.Values)
        {
            brandButton.Resources["ToggleButtonBackgroundChecked"] = accentSoft;
            brandButton.Resources["ToggleButtonBackgroundCheckedPointerOver"] = accentSoft;
            brandButton.Resources["ToggleButtonBackgroundCheckedPressed"] = accentSoft;
            brandButton.Resources["ToggleButtonBorderBrushChecked"] = accent;
            brandButton.Resources["ToggleButtonBorderBrushCheckedPointerOver"] = accent;
            brandButton.Resources["ToggleButtonBorderBrushCheckedPressed"] = accent;
            brandButton.Resources["ToggleButtonForegroundChecked"] = accent;
            brandButton.Resources["ToggleButtonForegroundCheckedPointerOver"] = accent;
            brandButton.Resources["ToggleButtonForegroundCheckedPressed"] = accent;
        }
        foreach (var row in RowsPanel.Children.OfType<LauncherRepositoryPickerRow>())
            row.ApplyPalette(surface, line, text, muted, accent, accentSoft);
    }

    /// <summary>Rebuild the item source from the catalogue, keeping the current selection.</summary>
    internal void Load(string? preferredRepo)
    {
        var catalog = LauncherRuntime.Catalog;
        // 只列出可部署的仓库：适配清单声明了可直接部署的构建产物。
        var projects = catalog.DeployableProjects();
        var summary = catalog.Summary();

        _items.Clear();
        foreach (var project in projects)
        {
            _items.Add(new PickerItem(
                project.Repo,
                project.Title.Length > 0 ? project.Title : project.Repo,
                project.Summary.Length > 0 ? project.Summary : project.StatusLabel,
                project.IconPath,
                project.Installed,
                project.Deployable,
                project.Buildable,
                project.Stars,
                project.InstalledVersion,
                project.Brands));
        }

        // 当前选择即使不在可部署列表里（例如从源码编译部署的端口）也要保住，
        // 否则会被悄悄换成别的仓库。
        bool keepSelection = preferredRepo is { Length: > 0 } &&
                             (_items.Any(item => Same(item.Repo, preferredRepo)) ||
                              catalog.Find(preferredRepo) is not null);
        if (keepSelection)
            SelectedRepo = preferredRepo!;
        else if (SelectedRepo.Length == 0 || !_items.Any(item => Same(item.Repo, SelectedRepo)))
            SelectedRepo = FirstSelectable();

        SummaryText.Text = string.Format(CultureInfo.CurrentCulture,
            _text.Get("repositoryPickerSummary"), summary.Total, summary.Deployable, summary.Installed);
        UpdatedText.Text = DescribeUpdatedAt(catalog);
        RebuildRows();
    }

    internal void Show(string? preferredRepo)
    {
        Load(preferredRepo);
        Visibility = Visibility.Visible;
        SearchBox.Text = string.Empty;
        RebuildRows();
        SearchBox.Focus(FocusState.Programmatic);
    }

    internal void Dismiss()
    {
        if (Visibility != Visibility.Visible)
            return;
        Visibility = Visibility.Collapsed;
        Dismissed?.Invoke(this, EventArgs.Empty);
    }

    private static bool Same(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private string FirstSelectable()
    {
        var installed = _items.FirstOrDefault(item => item.Installed);
        if (installed is not null)
            return installed.Repo;
        var deployable = _items.Where(item => item.Deployable)
            .OrderByDescending(item => item.Stars)
            .FirstOrDefault();
        return deployable?.Repo ?? _items.FirstOrDefault()?.Repo ?? string.Empty;
    }

    /// <summary>
    /// 品牌筛选：勾选的品牌之间是“或”，没打标的仓库按通用条目处理、始终显示。
    /// 官网卡片默认不过滤，这里若按官网的严格同组匹配，未标品牌的仓库会在首次启动
    /// 就被本机显卡默认勾选挡掉，所以未标品牌的仓库一律保留。
    /// </summary>
    private bool MatchesBrand(PickerItem item) =>
        _brands.Count == 0 || item.Brands.Count == 0 || item.Brands.Any(_brands.Contains);

    private static bool MatchesSearch(PickerItem item, string query) =>
        query.Length == 0 ||
        item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        item.Repo.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        item.Summary.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void RebuildRows()
    {
        if (_text is null)
            return;

        _rebuilding = true;
        RowsPanel.Children.Clear();

        string query = SearchBox.Text?.Trim() ?? string.Empty;
        var visible = _items
            .Where(item => MatchesBrand(item) && MatchesSearch(item, query))
            .OrderByDescending(item => item.Installed)
            .ThenByDescending(item => item.Stars)
            .ThenBy(item => item.Repo, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (visible.Count == 0)
        {
            RowsPanel.Children.Add(new TextBlock
            {
                Text = _text.Get("repositoryPickerEmpty"),
                FontSize = 11,
                Foreground = _mutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(6, 16, 6, 16),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
        }
        else
        {
            foreach (var item in visible)
            {
                var row = new LauncherRepositoryPickerRow(item.Repo, item.Title, item.Summary, item.Installed,
                    item.Deployable, item.Buildable, item.Stars, item.Brands)
                {
                    IsSelected = Same(item.Repo, SelectedRepo),
                };
                row.ApplyPalette(_surfaceBrush, _lineBrush, _textBrush, _mutedBrush, _accentBrush, _accentSoftBrush);
                row.ApplyStatusText(DescribeStatus(item));
                row.SetIcon(item.IconPath);
                row.Selected += RepositoryRow_Selected;
                RowsPanel.Children.Add(row);
            }
        }

        _rebuilding = false;
    }

    private string DescribeStatus(PickerItem item)
    {
        if (item.Installed)
            return string.Format(CultureInfo.CurrentCulture, _text.Get("repositoryRowInstalled"), item.Version);
        if (item.Deployable)
            return item.Stars > 0
                ? string.Format(CultureInfo.CurrentCulture, _text.Get("repositoryRowAvailable"), item.Stars)
                : _text.Get("repositoryRowAvailableNoStars");
        if (item.Buildable)
            return _text.Get("repositoryRowBuildOnly");
        return _text.Get("repositoryRowUnavailable");
    }

    private void RepositoryRow_Selected(object? sender, string repo)
    {
        if (_rebuilding || sender is not LauncherRepositoryPickerRow)
            return;
        SelectedRepo = repo;
        Dismiss();
        RepositoryChosen?.Invoke(this, repo);
    }
    private static string DescribeUpdatedAt(LauncherCatalog catalog)
    {
        try
        {
            var meta = catalog.CacheMeta();
            if (DateTime.TryParse(meta.FetchedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind,
                    out var fetched))
                return fetched.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);
        }
        catch (Exception error) when (error is IOException or FormatException or ArgumentException)
        {
        }
        return string.Empty;
    }

    internal static ImageSource? LoadIcon(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            if (!File.Exists(path))
                return null;
            var image = new BitmapImage { DecodePixelWidth = 64 };
            image.UriSource = new Uri(Path.GetFullPath(path));
            return image;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                                          or NotSupportedException or UriFormatException)
        {
            return null;
        }
    }

    /// <summary>带兜底的词条读取：字符串表里还没有这条时先用简中原文，不把 key 显示给用户。</summary>
    private string GetText(string key, string fallback)
    {
        string localized = _text.Get(key);
        return string.IsNullOrWhiteSpace(localized) || localized == key ? fallback : localized;
    }

    private void ReadPalette()
    {
        _surfaceBrush = (Brush)Resources["PanelSurfaceBrush"];
        _lineBrush = (Brush)Resources["PanelLineBrush"];
        _textBrush = (Brush)Resources["PanelTextBrush"];
        _mutedBrush = (Brush)Resources["PanelMutedBrush"];
        _accentBrush = (Brush)Resources["PanelAccentBrush"];
        _accentSoftBrush = (Brush)Resources["PanelAccentSoftBrush"];
    }

    /// <summary>NVIDIA / AMD / Intel 三枚品牌筛选按钮，显示名与官网标签一致。</summary>
    private void BuildBrandFilters()
    {
        foreach (string brand in LauncherRepositoryBrands.Order)
        {
            var button = new ToggleButton
            {
                Content = LauncherRepositoryBrands.LabelOf(brand),
                Tag = brand,
                FontSize = 11,
                MinWidth = 0,
                MinHeight = 26,
                Padding = new Thickness(9, 0, 9, 0),
                CornerRadius = new CornerRadius(6),
            };
            AutomationProperties.SetName(button, LauncherRepositoryBrands.LabelOf(brand));
            button.Click += BrandFilter_Click;
            _brandButtons[brand] = button;
            BrandFilterPanel.Children.Add(button);
        }
    }

    /// <summary>首次启动按本机显卡品牌勾选；之后一律用用户保存过的选择。</summary>
    private void LoadSavedBrands()
    {
        _brands.Clear();
        foreach (string brand in LauncherRepositoryFilterStore.SelectedBrands)
            _brands.Add(brand);
        SyncBrandButtons();
    }

    private void SyncBrandButtons()
    {
        foreach (var (brand, button) in _brandButtons)
            button.IsChecked = _brands.Contains(brand);
    }

    private void BrandFilter_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not ToggleButton button || button.Tag is not string brand)
            return;
        if (button.IsChecked == true)
            _brands.Add(brand);
        else
            _brands.Remove(brand);
        LauncherRepositoryFilterStore.SaveUserBrands(_brands);
        RebuildRows();
    }

    private void Scrim_Tapped(object sender, TappedRoutedEventArgs args)
    {
        args.Handled = true;
        Dismiss();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs args)
    {
        if (_rebuilding || _text is null)
            return;
        RebuildRows();
    }

    /// <summary>Escape closes the sheet without changing the selection.</summary>
    internal void HandleKey(Windows.System.VirtualKey key)
    {
        if (key == Windows.System.VirtualKey.Escape)
            Dismiss();
    }
}
