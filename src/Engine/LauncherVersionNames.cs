using System.Globalization;

namespace LauncherVI.Engine;

/// <summary>仓库版本名拆出来的日期与当日序号。</summary>
internal readonly record struct LauncherVersionStamp(DateTime Date, int Ordinal);

/// <summary>
/// 仓库索引里的版本名是 <c>&lt;上游日期&gt;_&lt;当日第几次&gt;</c>，例如 <c>20261203_1</c>。
/// 这里只负责把它拆成日期 + 序号（界面再翻成"2026-12-03 第1次构建"），
/// 以及给"按更新时间排序"提供一个可比较的时间。
/// </summary>
internal static class LauncherVersionNames
{
    /// <summary>把 <c>20261203_1</c> 拆成 (2026-12-03, 1)；不符合规律的返回 false。</summary>
    internal static bool TryParse(string? name, out LauncherVersionStamp stamp)
    {
        stamp = default;
        if (string.IsNullOrWhiteSpace(name))
            return false;

        string text = name.Trim();
        int separator = text.LastIndexOf('_');
        if (separator <= 0 || separator == text.Length - 1)
            return false;

        string datePart = text[..separator];
        string ordinalPart = text[(separator + 1)..];
        if (datePart.Length != 8)
            return false;
        if (!DateTime.TryParseExact(datePart, "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime date))
            return false;
        if (!int.TryParse(ordinalPart, NumberStyles.None, CultureInfo.InvariantCulture, out int ordinal) || ordinal <= 0)
            return false;

        stamp = new LauncherVersionStamp(date, ordinal);
        return true;
    }

    /// <summary>版本名解析不出来时退回目录里的构建时间；都没有就返回 <see cref="DateTime.MinValue"/>。</summary>
    internal static DateTime DateOf(string? versionName, string? builtAt)
    {
        if (TryParse(versionName, out var stamp))
            return stamp.Date;
        return ParseTime(builtAt);
    }

    internal static DateTime ParseTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return DateTime.MinValue;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime parsed)
            ? parsed.ToUniversalTime()
            : DateTime.MinValue;
    }
}
