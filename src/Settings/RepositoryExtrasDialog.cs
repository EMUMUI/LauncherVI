using System.Globalization;
using System.Runtime.InteropServices;
using LauncherVI.Engine;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace LauncherVI;

internal sealed record PendingRepositoryExtra(
    RepositoryExtra Extra,
    string Target,
    bool IsSeedExtra,
    string Title,
    string Description,
    long SizeBytes);

internal enum RepositoryExtrasDialogAction
{
    DownloadSelected,
    SkipAllTemporary,
}

internal sealed record RepositoryExtrasSelection(
    RepositoryExtrasDialogAction Action,
    IReadOnlyList<PendingRepositoryExtra> Selected,
    IReadOnlyList<PendingRepositoryExtra> Unselected);

/// <summary>
/// 部署 / 启动前的可选组件批量勾选弹窗：把同一仓库缺失的 extras 汇总成一张清单。
/// <para>
/// 有 Mod 时按 <see cref="RepositoryExtra.IsMod"/> 分成两步：第一页「可选组件」、第二页「Mod」，
/// 两页的勾选互不影响，最后一次性提交；组件默认勾选，Mod 默认不勾。只有一类时保持单页。
/// </para>
/// </summary>
internal static class RepositoryExtrasDialog
{
    /// <summary>两页共用的列表视口高度上限：切页不改变弹窗高度，内容少的页把余量摊到上下留白。</summary>
    private const double PageViewportHeight = 320;

    /// <summary>列表框里给底部「上一步 / 页码」那一行预留的高度。</summary>
    private const double NavRowAllowance = 54;

    private sealed class Section
    {
        internal required StackPanel Panel { get; init; }
        internal required List<(PendingRepositoryExtra Item, CheckBox Box)> Boxes { get; init; }
        internal CheckBox? SelectAll { get; init; }
        internal TextBlock? SelectAllLabel { get; init; }
        internal TextBlock? SizeText { get; init; }
    }

    internal static async Task<RepositoryExtrasSelection> ShowAsync(
        XamlRoot root,
        IReadOnlyList<PendingRepositoryExtra> items,
        LauncherText text,
        LauncherDialogTheme theme,
        DispatcherQueue dispatcher,
        CancellationToken token)
    {
        if (items.Count == 0)
            return new(RepositoryExtrasDialogAction.DownloadSelected, [], []);

        token.ThrowIfCancellationRequested();

        var mutedBrush = new SolidColorBrush(theme.Muted);
        var titleBrush = new SolidColorBrush(theme.Title);
        var accentBrush = new SolidColorBrush(theme.Accent);
        var onAccentBrush = new SolidColorBrush(theme.OnAccent);
        var itemBackground = new SolidColorBrush(theme.IsDark
            ? Color.FromArgb(18, 255, 255, 255)
            : Color.FromArgb(10, 0, 0, 0));
        var itemBorder = new SolidColorBrush(theme.Line);
        var corner = new CornerRadius(theme.Rounded ? 6 : 0);

        var rootPanel = new StackPanel
        {
            Spacing = 10,
            MinWidth = 380,
        };
        ApplyCheckBoxThemeResources(rootPanel.Resources, accentBrush, onAccentBrush);

        rootPanel.Children.Add(new TextBlock
        {
            Text = text.Get("extraBatchIntro"),
            FontSize = 12.5,
            Foreground = mutedBrush,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18,
        });

        var mods = items.Where(item => item.Extra.IsMod).ToList();
        var components = items.Where(item => !item.Extra.IsMod).ToList();
        bool splitPages = mods.Count > 0 && components.Count > 0;

        var sections = new List<Section>();

        Section BuildSection(IReadOnlyList<PendingRepositoryExtra> sectionItems,
            bool defaultChecked, string selectAllAutomationId)
        {
            var panel = new StackPanel { Spacing = 6 };
            var boxes = new List<(PendingRepositoryExtra Item, CheckBox Box)>(sectionItems.Count);
            CheckBox? sectionSelectAll = null;
            TextBlock? sectionSelectAllLabel = null;
            TextBlock? sectionSizeText = null;

            // The page title already names the category, so each page only carries its
            // Select All / estimated size row on top of the item cards.
            if (sectionItems.Count > 1)
            {
                var header = new Grid { ColumnSpacing = 12 };
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                sectionSelectAllLabel = new TextBlock
                {
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = titleBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                sectionSelectAll = new CheckBox
                {
                    Content = sectionSelectAllLabel,
                    IsChecked = defaultChecked,
                    IsThreeState = true,
                    MinWidth = 0,
                    MinHeight = 0,
                    Padding = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                };
                AutomationProperties.SetAutomationId(sectionSelectAll, selectAllAutomationId);
                AutomationProperties.SetName(sectionSelectAll, text.Get("extraBatchSelectAllName"));

                sectionSizeText = new TextBlock
                {
                    FontSize = 12,
                    Foreground = mutedBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                };

                Grid.SetColumn(sectionSelectAll, 0);
                Grid.SetColumn(sectionSizeText, 1);
                header.Children.Add(sectionSelectAll);
                header.Children.Add(sectionSizeText);
                panel.Children.Add(header);
            }

            var itemsPanel = new StackPanel { Spacing = 6 };
            foreach (PendingRepositoryExtra item in sectionItems)
            {
                bool hasDescription = !string.IsNullOrWhiteSpace(item.Description);
                var titleRow = new Grid { ColumnSpacing = 10 };
                titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var itemTitle = new TextBlock
                {
                    Text = item.Title,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = titleBrush,
                    TextWrapping = TextWrapping.Wrap,
                };
                Grid.SetColumn(itemTitle, 0);
                titleRow.Children.Add(itemTitle);

                if (item.SizeBytes > 0)
                {
                    var sizeBlock = new TextBlock
                    {
                        Text = LauncherPaths.FormatBytes(item.SizeBytes),
                        FontSize = 12,
                        Foreground = mutedBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetColumn(sizeBlock, 1);
                    titleRow.Children.Add(sizeBlock);
                }

                var itemContent = new StackPanel { Spacing = 3 };
                itemContent.Children.Add(titleRow);
                if (hasDescription)
                {
                    itemContent.Children.Add(new TextBlock
                    {
                        Text = item.Description,
                        FontSize = 12,
                        Foreground = mutedBrush,
                        TextWrapping = TextWrapping.Wrap,
                        LineHeight = 17,
                    });
                }

                var box = new CheckBox
                {
                    Content = itemContent,
                    IsChecked = defaultChecked,
                    MinWidth = 0,
                    MinHeight = 0,
                    Padding = hasDescription ? new Thickness(8, 5, 0, 2) : new Thickness(8, 0, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = hasDescription ? VerticalAlignment.Top : VerticalAlignment.Center,
                };
                AutomationProperties.SetAutomationId(box, "ExtraItem_" + item.Extra.Id);
                AutomationProperties.SetName(box, item.Title);

                itemsPanel.Children.Add(new Border
                {
                    Background = itemBackground,
                    BorderBrush = itemBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = corner,
                    Padding = new Thickness(10, 8, 10, 8),
                    Child = box,
                });
                boxes.Add((item, box));
            }
            panel.Children.Add(itemsPanel);
            return new Section
            {
                Panel = panel,
                Boxes = boxes,
                SelectAll = sectionSelectAll,
                SelectAllLabel = sectionSelectAllLabel,
                SizeText = sectionSizeText,
            };
        }

        if (components.Count > 0)
            sections.Add(BuildSection(components, defaultChecked: true, "ExtrasSelectAllComponents"));
        if (mods.Count > 0)
            sections.Add(BuildSection(mods, defaultChecked: false, "ExtrasSelectAllMods"));

        int currentPage = 0;
        var pageHost = new Grid();
        var pageScrolls = new List<ScrollViewer>(sections.Count);

        // Both pages get the same height: the taller page decides it (capped at the viewport
        // limit), so a one-card page never sits inside a fixed 300px void. The spare height of
        // the shorter page is then split above and below its cards by BalancePage.
        const double MeasureWidth = 540;
        double tallestContent = 0;
        foreach (Section section in sections)
        {
            section.Panel.Measure(new Size(MeasureWidth, double.PositiveInfinity));
            tallestContent = Math.Max(tallestContent, section.Panel.DesiredSize.Height);
        }
        double pageHeight = Math.Clamp(tallestContent + NavRowAllowance, 148, PageViewportHeight);

        for (int index = 0; index < sections.Count; index++)
        {
            Section section = sections[index];
            // Both pages share one fixed viewport height, so flipping between them never
            // resizes the dialog. A page with only one or two cards gets its spare height
            // split above and below the cards instead of leaving one blank strip at the bottom.
            var sectionScroll = new ScrollViewer
            {
                Content = section.Panel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0, 0, 12, 0),
            };
            AutomationProperties.SetAutomationId(sectionScroll,
                section.Boxes.Any(entry => entry.Item.Extra.IsMod) ? "ExtrasListMods" : "ExtrasListComponents");
            int pageIndex = index;
            sectionScroll.SizeChanged += (_, _) => BalancePage(pageIndex);
            pageScrolls.Add(sectionScroll);
            pageHost.Children.Add(sectionScroll);
        }

        // Give a sparse page even padding above and below: measure what the cards actually
        // take, then hand the leftover to both edges. Overflowing pages keep margin 0 and scroll.
        void BalancePage(int index)
        {
            if (index < 0 || index >= sections.Count)
                return;
            Section section = sections[index];
            ScrollViewer scroll = pageScrolls[index];
            if (scroll.Visibility != Visibility.Visible)
                return;
            double viewport = scroll.ActualHeight > 0 ? scroll.ActualHeight : PageViewportHeight;
            double content = 0;
            foreach (UIElement child in section.Panel.Children)
            {
                if (child is FrameworkElement element)
                    content += element.ActualHeight;
            }
            int childCount = section.Panel.Children.Count;
            if (childCount > 1)
                content += section.Panel.Spacing * (childCount - 1);
            double spare = viewport - scroll.Padding.Top - scroll.Padding.Bottom - content;
            double pad = spare > 2 ? spare / 2 : 0;
            var margin = new Thickness(0, pad, 0, pad);
            if (section.Panel.Margin != margin)
                section.Panel.Margin = margin;
        }

        // One framed list area holds every page: the frame height comes from the tallest page
        // (capped), so switching steps never resizes the dialog, and the page nav lives inside
        // the frame at the bottom instead of taking an extra row outside it.
        var frameContent = new Grid();
        frameContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        frameContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(pageHost, 0);
        frameContent.Children.Add(pageHost);

        var backButton = new Button
        {
            Content = text.Get("extraPageBack"),
            MinWidth = 0,
            Padding = new Thickness(12, 4, 12, 4),
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(backButton, "ExtrasBackButton");
        var pageIndicator = new TextBlock
        {
            FontSize = 12,
            Foreground = mutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        AutomationProperties.SetAutomationId(pageIndicator, "ExtrasPageIndicator");

        var navRow = new Grid { Margin = new Thickness(0, 10, 12, 0) };
        navRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        navRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(backButton, 0);
        Grid.SetColumn(pageIndicator, 1);
        navRow.Children.Add(backButton);
        navRow.Children.Add(pageIndicator);
        Grid.SetRow(navRow, 1);
        frameContent.Children.Add(navRow);

        var frame = new Border
        {
            Height = pageHeight,
            Background = new SolidColorBrush(theme.IsDark
                ? Color.FromArgb(10, 255, 255, 255)
                : Color.FromArgb(6, 0, 0, 0)),
            BorderBrush = itemBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = corner,
            Padding = new Thickness(12, 10, 0, 10),
            Child = frameContent,
        };
        rootPanel.Children.Add(frame);

        // Page identity lives in the dialog title; the step number stays inside the frame.
        var titleText = new TextBlock
        {
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = titleBrush,
            TextWrapping = TextWrapping.Wrap,
        };

        LauncherCornerStyle.Sweep(rootPanel, theme.Rounded);

        var dialog = LauncherDialog.Create(
            root,
            theme,
            titleText.Text,
            rootPanel,
            primaryButtonText: splitPages ? text.Get("extraPageNext") : FormatDownloadButton(text, items.Count),
            closeButtonText: text.Get("extraDownloadSkip"),
            defaultButton: ContentDialogButton.Primary);
        dialog.Title = titleText;
        dialog.Resources["ContentDialogMaxWidth"] = 620d;
        AutomationProperties.SetAutomationId(dialog, "RepositoryExtrasDialog");
        dialog.IsPrimaryButtonEnabled = !splitPages && items.Count > 0;

        bool syncing = false;
        void UpdatePage()
        {
            for (int i = 0; i < pageScrolls.Count; i++)
                pageScrolls[i].Visibility = i == currentPage ? Visibility.Visible : Visibility.Collapsed;
            int shownPage = currentPage;
            dispatcher.TryEnqueue(() => BalancePage(shownPage));

            bool isModPage = sections[currentPage].Boxes[0].Item.Extra.IsMod;
            titleText.Text = isModPage ? text.Get("extraSectionModsTitle") : text.Get("extraSectionComponentsTitle");

            if (splitPages)
            {
                backButton.Visibility = currentPage == 0 ? Visibility.Collapsed : Visibility.Visible;
                pageIndicator.Text = string.Format(CultureInfo.CurrentCulture,
                    text.Get("extraPageNumberFormat"), currentPage + 1, sections.Count);
                pageIndicator.Visibility = Visibility.Visible;
                dialog.PrimaryButtonText = currentPage == 0 ? text.Get("extraPageNext") : FormatDownloadButton(text, CountSelected());
                dialog.IsPrimaryButtonEnabled = currentPage == 0 || CountSelected() > 0;
            }
            else
            {
                backButton.Visibility = Visibility.Collapsed;
                pageIndicator.Visibility = Visibility.Collapsed;
                dialog.PrimaryButtonText = FormatDownloadButton(text, CountSelected());
                dialog.IsPrimaryButtonEnabled = CountSelected() > 0;
            }
        }

        int CountSelected() => sections.Sum(section => section.Boxes.Count(entry => entry.Box.IsChecked == true));

        void UpdateSummary()
        {
            foreach (Section section in sections)
            {
                int sectionSelected = 0;
                long sectionBytes = 0;
                foreach (var (item, box) in section.Boxes)
                {
                    if (box.IsChecked == true)
                    {
                        sectionSelected++;
                        if (item.SizeBytes > 0)
                            sectionBytes += item.SizeBytes;
                    }
                }

                if (section.SelectAll is not null && section.SelectAllLabel is not null)
                {
                    syncing = true;
                    try
                    {
                        section.SelectAll.IsChecked = sectionSelected == 0
                            ? false
                            : sectionSelected == section.Boxes.Count
                                ? true
                                : null;
                        section.SelectAllLabel.Text = string.Format(CultureInfo.CurrentCulture,
                            text.Get("extraBatchSelectAllFormat"), sectionSelected, section.Boxes.Count);
                    }
                    finally { syncing = false; }
                }

                if (section.SizeText is not null)
                {
                    if (sectionBytes > 0)
                    {
                        section.SizeText.Text = string.Format(CultureInfo.CurrentCulture,
                            text.Get("extraBatchTotalSizeFormat"), LauncherPaths.FormatBytes(sectionBytes));
                        section.SizeText.Visibility = Visibility.Visible;
                    }
                    else
                        section.SizeText.Visibility = Visibility.Collapsed;
                }
            }
            UpdatePage();
        }

        backButton.Click += (_, _) =>
        {
            if (!splitPages || currentPage <= 0)
                return;
            currentPage--;
            UpdatePage();
        };
        // The dialog's primary button advances to the next step instead of closing;
        // only the last page lets the ContentDialog finish with a Primary result.
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (!splitPages || currentPage >= sections.Count - 1)
                return;
            args.Cancel = true;
            currentPage++;
            UpdatePage();
        };

        foreach (Section section in sections)
        {
            if (section.SelectAll is { } sectionSelectAll)
            {
                sectionSelectAll.Click += (_, _) =>
                {
                    if (syncing)
                        return;
                    bool nextState = !section.Boxes.All(entry => entry.Box.IsChecked == true);
                    syncing = true;
                    try
                    {
                        foreach (var (_, box) in section.Boxes)
                            box.IsChecked = nextState;
                    }
                    finally { syncing = false; }
                    UpdateSummary();
                };
            }
            foreach (var (_, box) in section.Boxes)
            {
                box.Checked += (_, _) => { if (!syncing) UpdateSummary(); };
                box.Unchecked += (_, _) => { if (!syncing) UpdateSummary(); };
            }
        }

        UpdateSummary();

        token.ThrowIfCancellationRequested();

        bool dialogOpen = true;
        void HideIfOpen()
        {
            if (!dialogOpen)
                return;
            try
            {
                dialog.Hide();
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                // Window or dialog may already be tearing down.
            }
        }

        using var dismiss = token.Register(() =>
        {
            if (dispatcher.HasThreadAccess)
                HideIfOpen();
            else
                dispatcher.TryEnqueue(HideIfOpen);
        });
        ContentDialogResult choice;
        try
        {
            choice = await LauncherDialog.ShowSerializedAsync(dialog, "launch");
        }
        finally
        {
            dialogOpen = false;
        }
        token.ThrowIfCancellationRequested();

        if (choice != ContentDialogResult.Primary)
            return new(RepositoryExtrasDialogAction.SkipAllTemporary, [], items);

        var selected = new List<PendingRepositoryExtra>(items.Count);
        var unselected = new List<PendingRepositoryExtra>();
        foreach (Section section in sections)
        {
            foreach (var (item, box) in section.Boxes)
            {
                if (box.IsChecked == true)
                    selected.Add(item);
                else
                    unselected.Add(item);
            }
        }

        return new(RepositoryExtrasDialogAction.DownloadSelected, selected, unselected);
    }

    private static void ApplyCheckBoxThemeResources(ResourceDictionary resources, SolidColorBrush accent,
        SolidColorBrush onAccent)
    {
        resources["CheckBoxCheckBackgroundStrokeChecked"] = accent;
        resources["CheckBoxCheckBackgroundStrokeCheckedPointerOver"] = accent;
        resources["CheckBoxCheckBackgroundStrokeCheckedPressed"] = accent;
        resources["CheckBoxCheckBackgroundFillChecked"] = accent;
        resources["CheckBoxCheckBackgroundFillCheckedPointerOver"] = accent;
        resources["CheckBoxCheckBackgroundFillCheckedPressed"] = accent;
        resources["CheckBoxCheckBackgroundStrokeIndeterminate"] = accent;
        resources["CheckBoxCheckBackgroundStrokeIndeterminatePointerOver"] = accent;
        resources["CheckBoxCheckBackgroundStrokeIndeterminatePressed"] = accent;
        resources["CheckBoxCheckBackgroundFillIndeterminate"] = accent;
        resources["CheckBoxCheckBackgroundFillIndeterminatePointerOver"] = accent;
        resources["CheckBoxCheckBackgroundFillIndeterminatePressed"] = accent;
        resources["CheckBoxCheckGlyphForegroundChecked"] = onAccent;
        resources["CheckBoxCheckGlyphForegroundCheckedPointerOver"] = onAccent;
        resources["CheckBoxCheckGlyphForegroundCheckedPressed"] = onAccent;
        resources["CheckBoxCheckGlyphForegroundIndeterminate"] = onAccent;
        resources["CheckBoxCheckGlyphForegroundIndeterminatePointerOver"] = onAccent;
        resources["CheckBoxCheckGlyphForegroundIndeterminatePressed"] = onAccent;
    }

    private static string FormatDownloadButton(LauncherText text, int selectedCount) =>
        selectedCount > 0
            ? string.Format(CultureInfo.CurrentCulture, text.Get("extraBatchDownloadCountFormat"), selectedCount)
            : text.Get("extraBatchDownloadNone");
}
