using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LauncherVI;

public sealed partial class MainWindow
{
    private readonly Dictionary<DashboardCardKind, LauncherDashboardCard> _dashboardCards = new();
    private readonly Dictionary<LauncherDashboardCard, int> _dashboardCardExits = new();
    private LauncherDashboardCardOptions _dashboardCardOptions = LauncherDashboardCardOptions.Defaults;
    private CancellationTokenSource? _dashboardCardsRequest;
    private Brush? _dashboardSurfaceBrush;
    private Brush? _dashboardLineBrush;
    private Brush? _dashboardTextBrush;
    private Brush? _dashboardMutedBrush;
    private Brush? _dashboardAccentBrush;
    private Brush? _dashboardAccentSoftBrush;
    private long _dashboardCardsRequestGeneration;
    private int _dashboardCardExitGeneration;
    private bool _dashboardCardsInitialized;

    private enum DashboardCardKind
    {
        Progress,
        Timeline,
        Archive
    }

    internal void ApplyDashboardCardsPalette(Brush surface, Brush line, Brush text, Brush muted,
        Brush accent, Brush accentSoft)
    {
        _dashboardSurfaceBrush = surface;
        _dashboardLineBrush = line;
        _dashboardTextBrush = text;
        _dashboardMutedBrush = muted;
        _dashboardAccentBrush = accent;
        _dashboardAccentSoftBrush = accentSoft;

        foreach (var card in _dashboardCards.Values)
            ApplyDashboardCardPalette(card);
    }

    private void ApplyDashboardCardsPalette(LauncherPalette palette, bool highContrast)
    {
        var accent = highContrast ? palette.Text : palette.AccentStrong;
        var accentSoft = highContrast ? palette.Surface : palette.AccentSoft;
        ApplyDashboardCardsPalette(new SolidColorBrush(palette.Surface), new SolidColorBrush(palette.Line),
            new SolidColorBrush(palette.Text), new SolidColorBrush(palette.Muted), new SolidColorBrush(accent),
            new SolidColorBrush(accentSoft));
    }

    private void DashboardCards_Loaded(object sender, RoutedEventArgs args)
    {
        InitializeDashboardCards();
    }

    private Task RefreshDashboardCardsAsync()
    {
        InitializeDashboardCards();
        return Task.CompletedTask;
    }

    private void InitializeDashboardCards()
    {
        if (_dashboardCardsInitialized)
            return;

        _dashboardCardsInitialized = true;
        ScaledContent.Loaded -= DashboardCards_Loaded;
        PreferencesPane.AppearanceChanged += DashboardCardsAppearanceChanged;
        Closed += DashboardCardsWindow_Closed;
        ApplyDashboardCardsPaletteFromRoot();
        UpdateDashboardCards(LauncherDashboardCardsPreferences.Load());
    }

    private void DashboardCardsAppearanceChanged(object? sender, LauncherAppearanceSettings settings) =>
        ApplyDashboardCardsPaletteFromRoot();

    private void DashboardCardsChanged(object? sender, LauncherDashboardCardsChangedEventArgs args) =>
        UpdateDashboardCards(args.Options);

    private void DashboardCardsWindow_Closed(object sender, WindowEventArgs args)
    {
        PreferencesPane.DashboardCardsChanged -= DashboardCardsChanged;
        PreferencesPane.AppearanceChanged -= DashboardCardsAppearanceChanged;
        CancelDashboardCardsRequest();
    }

    private void DashboardCardsViewport_SizeChanged(object sender, SizeChangedEventArgs args) =>
        LayoutDashboardCards();

    private void ApplyDashboardCardsPaletteFromRoot() => ApplyDashboardCardsPalette(
        (Brush)Root.Resources["SurfaceBrush"],
        (Brush)Root.Resources["LineBrush"],
        (Brush)Root.Resources["TextBrush"],
        (Brush)Root.Resources["MutedBrush"],
        (Brush)Root.Resources["GreetingAccentBrush"],
        (Brush)Root.Resources["BadgeBrush"]);

    private void ApplyDashboardCardPalette(LauncherDashboardCard card)
    {
        if (_dashboardSurfaceBrush is null || _dashboardLineBrush is null || _dashboardTextBrush is null ||
            _dashboardMutedBrush is null || _dashboardAccentBrush is null || _dashboardAccentSoftBrush is null)
            return;

        card.ApplyPalette(_dashboardSurfaceBrush, _dashboardLineBrush, _dashboardTextBrush, _dashboardMutedBrush,
            _dashboardAccentBrush, _dashboardAccentSoftBrush);
    }

    private void UpdateDashboardCards(LauncherDashboardCardOptions options)
    {
        _dashboardCardOptions = options;
        if (options.AnyEnabled)
            DashboardCardsHost.Visibility = Visibility.Visible;

        SyncDashboardCard(DashboardCardKind.Progress, options.ShowProjectProgress, 0);
        SyncDashboardCard(DashboardCardKind.Timeline, options.ShowNewsTimeline, 65);
        SyncDashboardCard(DashboardCardKind.Archive, options.ShowEngineeringArchive, 130);
        LayoutDashboardCards();

        long generation = CancelDashboardCardsRequest();
        if (!options.AnyEnabled)
        {
            if (DashboardCardsPanel.Children.Count == 0)
                DashboardCardsHost.Visibility = Visibility.Collapsed;
            return;
        }

        var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _dashboardCardsRequest = request;
        _ = RefreshDashboardCardsAsync(options, generation, request);
    }

    private void SyncDashboardCard(DashboardCardKind kind, bool enabled, int delayMilliseconds)
    {
        if (enabled)
        {
            if (!_dashboardCards.TryGetValue(kind, out var card))
            {
                card = CreateDashboardCard(kind);
                _dashboardCards.Add(kind, card);
                DashboardCardsPanel.Children.Add(card);
                ApplyDashboardCardPalette(card);
                card.AnimateIn(_reduceMotion, delayMilliseconds);
            }
            else if (_dashboardCardExits.Remove(card))
            {
                card.AnimateIn(_reduceMotion, 0);
            }
            return;
        }

        if (!_dashboardCards.TryGetValue(kind, out var existing) || _dashboardCardExits.ContainsKey(existing))
            return;

        int exitGeneration = ++_dashboardCardExitGeneration;
        _dashboardCardExits[existing] = exitGeneration;
        existing.AnimateOut(_reduceMotion, () => CompleteDashboardCardExit(kind, existing, exitGeneration));
    }

    private LauncherDashboardCard CreateDashboardCard(DashboardCardKind kind)
    {
        var card = new LauncherDashboardCard
        {
            Width = DashboardCardsPanel.ActualWidth > 0 ? DashboardCardsPanel.ActualWidth : 365,
            Height = 112,
            IsTabStop = false,
            IsHitTestVisible = false
        };
        SetDashboardCardContent(card, kind, null, animateChange: false);
        return card;
    }

    private void CompleteDashboardCardExit(DashboardCardKind kind, LauncherDashboardCard card, int generation)
    {
        if (!_dashboardCardExits.TryGetValue(card, out int currentGeneration) || currentGeneration != generation ||
            IsDashboardCardEnabled(kind))
            return;

        _dashboardCardExits.Remove(card);
        DashboardCardsPanel.Children.Remove(card);
        _dashboardCards.Remove(kind);
        if (_dashboardCardOptions.AnyEnabled)
            LayoutDashboardCards();
        else if (DashboardCardsPanel.Children.Count == 0)
            DashboardCardsHost.Visibility = Visibility.Collapsed;
    }

    private bool IsDashboardCardEnabled(DashboardCardKind kind) => kind switch
    {
        DashboardCardKind.Progress => _dashboardCardOptions.ShowProjectProgress,
        DashboardCardKind.Timeline => _dashboardCardOptions.ShowNewsTimeline,
        DashboardCardKind.Archive => _dashboardCardOptions.ShowEngineeringArchive,
        _ => false
    };

    private void LayoutDashboardCards()
    {
        double width = DashboardCardsPanel.ActualWidth;
        if (width <= 0)
            return;

        foreach (var card in _dashboardCards.Values)
            card.Width = width;
    }

    private long CancelDashboardCardsRequest()
    {
        long generation = ++_dashboardCardsRequestGeneration;
        var request = _dashboardCardsRequest;
        _dashboardCardsRequest = null;
        if (request is not null)
        {
            request.Cancel();
            request.Dispose();
        }
        return generation;
    }

    private async Task RefreshDashboardCardsAsync(LauncherDashboardCardOptions options, long generation,
        CancellationTokenSource request)
    {
        var requestToken = request.Token;
        try
        {
            var snapshot = await LauncherDashboardCardsClient.FetchAsync(_text.Language, requestToken);
            if (IsCurrentDashboardRequest(options, generation, request))
                ApplyDashboardSnapshot(snapshot);
        }
        catch (OperationCanceledException) when (requestToken.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentDashboardRequest(options, generation, request))
                ApplyDashboardSnapshot(null);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or
                                      JsonException or InvalidOperationException or NotSupportedException or UriFormatException)
        {
            if (IsCurrentDashboardRequest(options, generation, request))
                ApplyDashboardSnapshot(null);
        }
        finally
        {
            if (ReferenceEquals(_dashboardCardsRequest, request))
            {
                _dashboardCardsRequest = null;
                request.Dispose();
            }
        }
    }

    private bool IsCurrentDashboardRequest(LauncherDashboardCardOptions options, long generation,
        CancellationTokenSource request) =>
        !_closed && DashboardCardsHost.IsLoaded && generation == _dashboardCardsRequestGeneration &&
        ReferenceEquals(_dashboardCardsRequest, request) && _dashboardCardOptions == options;

    private void ApplyDashboardSnapshot(LauncherDashboardCardsSnapshot? snapshot)
    {
        foreach (var (kind, card) in _dashboardCards)
        {
            if (!IsDashboardCardEnabled(kind))
                continue;

            bool changed = SetDashboardCardContent(card, kind, snapshot, animateChange: true);
            if (changed && !_dashboardCardExits.ContainsKey(card))
                card.AnimateChange(_reduceMotion);
        }
    }

    private bool SetDashboardCardContent(LauncherDashboardCard card, DashboardCardKind kind,
        LauncherDashboardCardsSnapshot? snapshot, bool animateChange)
    {
        string stale = snapshot?.IsStale == true ? _text.Get("dashboardStale") : string.Empty;
        string title;
        string primary;
        string detail;
        string glyph;
        bool compactPrimary;

        switch (kind)
        {
            case DashboardCardKind.Progress:
                title = _text.Get("dashboardCardProgress");
                primary = snapshot?.ProgressScore is decimal score
                    ? $"{score.ToString("0.#", DashboardCulture)}%"
                    : _text.Get("dashboardProgressUnavailable");
                detail = snapshot?.FurthestMilestone ??
                    (snapshot?.RankedCount is int ranked ? FormatDashboard("dashboardRankedCount", ranked) : string.Empty);
                glyph = "\uE9D9";
                compactPrimary = false;
                break;
            case DashboardCardKind.Timeline:
                title = _text.Get("dashboardCardTimeline");
                primary = snapshot?.LatestNews?.Title ?? _text.Get("dashboardTimelineUnavailable");
                detail = snapshot?.LatestNews?.Date ?? string.Empty;
                glyph = "\uE787";
                compactPrimary = true;
                break;
            default:
                title = _text.Get("dashboardCardArchive");
                primary = snapshot?.ProjectCount is int projectCount
                    ? projectCount.ToString("N0", DashboardCulture)
                    : _text.Get("dashboardArchiveUnavailable");
                detail = snapshot?.ActiveThisWeek is int active
                    ? FormatDashboard("dashboardActiveWeek", active)
                    : snapshot is null || snapshot.ProjectCount is null
                        ? string.Empty
                        : _text.Get("dashboardArchiveUnavailable");
                glyph = "\uE8B7";
                compactPrimary = false;
                break;
        }

        bool changed = card.SetContent(title, primary, detail, glyph, stale, compactPrimary);
        return animateChange && changed;
    }

    private string FormatDashboard(string key, int value) =>
        string.Format(DashboardCulture, _text.Get(key), value.ToString("N0", DashboardCulture));

    private CultureInfo DashboardCulture => CultureInfo.GetCultureInfo(_text.Language switch
    {
        "zh-Hant" => "zh-TW",
        "en" => "en-US",
        "ja" => "ja-JP",
        _ => "zh-CN"
    });
}
