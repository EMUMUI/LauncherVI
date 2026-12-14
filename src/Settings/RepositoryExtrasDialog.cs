using System.Globalization;
using System.Runtime.InteropServices;
using LauncherVI.Engine;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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
/// 部署 / 启动前的可选组件批量勾选弹窗：把同一仓库缺失的所有 extras 汇总到一张清单里，
/// 默认全选，避免组件较多时连续弹出多个确认框。
/// </summary>
internal static class RepositoryExtrasDialog
{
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
        bool splitColumns = mods.Count > 0 && components.Count > 0;
        if (splitColumns)
            rootPanel.MinWidth = 760;

        var sections = new List<Section>();

        Section BuildSection(IReadOnlyList<PendingRepositoryExtra> sectionItems, string title,
            bool defaultChecked, string selectAllAutomationId, bool showTitle)
        {
            var panel = new StackPanel { Spacing = 6 };
            var boxes = new List<(PendingRepositoryExtra Item, CheckBox Box)>(sectionItems.Count);
            CheckBox? sectionSelectAll = null;
            TextBlock? sectionSelectAllLabel = null;
            TextBlock? sectionSizeText = null;

            if (showTitle || sectionItems.Count > 1)
            {
                var header = new Grid { ColumnSpacing = 12 };
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                if (showTitle)
                {
                    var titleBlock = new TextBlock
                    {
                        Text = title,
                        FontSize = 14,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = titleBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextWrapping = TextWrapping.Wrap,
                    };
                    Grid.SetColumn(titleBlock, 0);
                    header.Children.Add(titleBlock);
                }

                var headerActions = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                sectionSizeText = new TextBlock
                {
                    FontSize = 12,
                    Foreground = mutedBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                headerActions.Children.Add(sectionSizeText);

                if (sectionItems.Count > 1)
                {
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
                    headerActions.Children.Add(sectionSelectAll);
                }

                if (showTitle)
                {
                    Grid.SetColumn(headerActions, 1);
                    header.Children.Add(headerActions);
                }
                else
                {
                    // Single group keeps the compact legacy header: Select All on the left, size on the right.
                    if (sectionSelectAll is not null)
                    {
                        Grid.SetColumn(sectionSelectAll, 0);
                        header.Children.Add(sectionSelectAll);
                    }
                    Grid.SetColumn(sectionSizeText, 1);
                    header.Children.Add(sectionSizeText);
                }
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
            sections.Add(BuildSection(components, text.Get("extraSectionComponentsTitle"),
                defaultChecked: true, "ExtrasSelectAllComponents", showTitle: splitColumns));
        if (mods.Count > 0)
            sections.Add(BuildSection(mods, text.Get("extraSectionModsTitle"),
                defaultChecked: false, "ExtrasSelectAllMods", showTitle: splitColumns));

        var listArea = new Grid { ColumnSpacing = 16 };
        AutomationProperties.SetAutomationId(listArea, "ExtrasList");
        if (splitColumns)
        {
            listArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            listArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < sections.Count; i++)
            {
                // Each category has its own scroll viewport and select-all controls.
                var sectionScroll = LauncherDialog.Scroll(sections[i].Panel, maxHeight: 320);
                sectionScroll.Padding = new Thickness(0, 0, 8, 0);
                Grid.SetColumn(sectionScroll, i);
                listArea.Children.Add(sectionScroll);
            }
            rootPanel.Children.Add(listArea);
        }
        else
        {
            Section section = sections[0];
            var sectionScroll = LauncherDialog.Scroll(section.Panel, maxHeight: 320);
            sectionScroll.Padding = new Thickness(0, 0, 12, 0);
            AutomationProperties.SetAutomationId(sectionScroll, "ExtrasList");
            rootPanel.Children.Add(sectionScroll);
        }

        LauncherCornerStyle.Sweep(rootPanel, theme.Rounded);

        var dialog = LauncherDialog.Create(
            root,
            theme,
            text.Get("extraBatchTitle"),
            rootPanel,
            primaryButtonText: FormatDownloadButton(text, items.Count),
            closeButtonText: text.Get("extraDownloadSkip"),
            defaultButton: ContentDialogButton.Primary);
        dialog.Resources["ContentDialogMaxWidth"] = splitColumns ? 900d : 620d;
        AutomationProperties.SetAutomationId(dialog, "RepositoryExtrasDialog");

        bool syncing = false;
        void UpdateSummary()
        {
            int selectedCount = 0;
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
                selectedCount += sectionSelected;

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

            dialog.PrimaryButtonText = FormatDownloadButton(text, selectedCount);
            dialog.IsPrimaryButtonEnabled = selectedCount > 0;
        }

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
