using System.Globalization;

namespace LauncherVI;

internal enum WorkshopSortMode
{
    Newest,
    Featured,
    Downloads,
    Name,
}

internal static class WorkshopCatalogSort
{
    internal static DateTimeOffset EffectiveUpdatedAt(WorkshopItem item)
    {
        if (TryParseTimestamp(item.UpdatedAt, out var updated))
            return updated;
        if (TryParseTimestamp(item.PublishedAt, out var published))
            return published;
        return DateTimeOffset.MinValue;
    }

    internal static List<WorkshopItem> Order(
        IEnumerable<WorkshopItem> items,
        WorkshopSortMode mode,
        string language,
        string? highlightedKey = null,
        IReadOnlyList<string>? recentOrder = null)
    {
        Dictionary<string, int>? recentIndex = null;
        if (recentOrder is { Count: > 0 })
        {
            recentIndex = new Dictionary<string, int>(recentOrder.Count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < recentOrder.Count; i++)
                recentIndex.TryAdd(recentOrder[i], i);
        }

        static string Key(WorkshopItem item) => $"{item.Kind}:{item.Id}";

        var ordered = items
            .OrderBy(row => recentIndex is not null && recentIndex.TryGetValue(Key(row), out int idx) ? idx : 0)
            .ThenByDescending(row => !string.IsNullOrEmpty(highlightedKey) &&
                string.Equals(Key(row), highlightedKey, StringComparison.OrdinalIgnoreCase));

        return (mode switch
        {
            WorkshopSortMode.Featured => ordered
                .ThenBy(row => row.Kind switch { "mod" => 0, "theme" => 1, _ => 2 })
                .ThenByDescending(row => row.Featured)
                .ThenByDescending(row => row.Downloads)
                .ThenBy(row => row.LocalizedTitle(language), StringComparer.OrdinalIgnoreCase),
            WorkshopSortMode.Downloads => ordered
                .ThenByDescending(row => row.Downloads)
                .ThenByDescending(EffectiveUpdatedAt)
                .ThenBy(row => row.LocalizedTitle(language), StringComparer.OrdinalIgnoreCase),
            WorkshopSortMode.Name => ordered
                .ThenBy(row => row.LocalizedTitle(language), StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(EffectiveUpdatedAt),
            _ => ordered
                .ThenByDescending(EffectiveUpdatedAt)
                .ThenByDescending(row => row.Downloads)
                .ThenBy(row => row.LocalizedTitle(language), StringComparer.OrdinalIgnoreCase),
        }).ToList();
    }

    private static bool TryParseTimestamp(string? value, out DateTimeOffset timestamp)
    {
        if (!string.IsNullOrWhiteSpace(value) &&
            DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal, out timestamp))
            return true;
        timestamp = DateTimeOffset.MinValue;
        return false;
    }
}
