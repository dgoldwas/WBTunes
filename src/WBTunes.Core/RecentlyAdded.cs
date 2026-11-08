using System.Globalization;

namespace WBTunes.Core;

/// <summary>The date-range sections of the Recently Added view, as in iTunes: This Week (last 7 days), This Month (last 30 days),
/// Last 3 Months, Last 6 Months and Last Year, newest first. Each album falls in the newest range that holds the day its first song
/// was added. Albums older than a year fall under their calendar year.</summary>
public static class RecentlyAdded
{
    /// <summary>The choices for how far back the view reaches, by stored value and label. "All" sets no limit.</summary>
    public static readonly IReadOnlyList<(string Value, string Label)> Ranges = new[]
    {
        ("Month", "This month"), ("3Months", "Last 3 months"), ("6Months", "Last 6 months"), ("Year", "Last year"), ("All", "All")
    };

    public const string DefaultRange = "All";

    public static string Normalize(string? range) => Ranges.Any(r => r.Value == range) ? range! : DefaultRange;

    /// <summary>The first local day a range covers, counting today, or null for no limit.</summary>
    public static DateTime? FirstDay(string? range, DateTime today) => Normalize(range) switch
    {
        "Month" => today.Date.AddDays(-29),
        "3Months" => today.Date.AddMonths(-3),
        "6Months" => today.Date.AddMonths(-6),
        "Year" => today.Date.AddYears(-1),
        _ => null
    };

    /// <summary>The earliest stored date_added a range admits, in the library's UTC round-trip format, or null for no limit.</summary>
    public static string? AddedSince(string? range, DateTime today) =>
        FirstDay(range, today) is { } first ? DateTime.SpecifyKind(first, DateTimeKind.Local).ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) : null;

    /// <summary>The section heading for an album whose first song was added on the given date.</summary>
    public static string Section(string dateAdded, DateTime today)
    {
        if (!DateTimeOffset.TryParse(dateAdded, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)) return "Date unknown";
        var day = parsed.ToLocalTime().Date;
        today = today.Date;
        if (day >= today.AddDays(-6)) return "This Week";
        if (day >= today.AddDays(-29)) return "This Month";
        if (day >= today.AddMonths(-3)) return "Last 3 Months";
        if (day >= today.AddMonths(-6)) return "Last 6 Months";
        if (day >= today.AddYears(-1)) return "Last Year";
        return day.Year.ToString(CultureInfo.InvariantCulture);
    }
}
