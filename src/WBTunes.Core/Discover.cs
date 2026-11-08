using System.Globalization;

namespace WBTunes.Core;

/// <summary>An album as Discover sees it: who it belongs to, how much of it has been heard, and when it was last played and added.
/// Album, Owner and Compilation pick out its songs the way the Albums view does.</summary>
public sealed record AlbumSummary(string Album, string Owner, bool Compilation, string Artist, long Tracks, long PlayedTracks, string LastPlayed, string DateAdded, int Year, long FirstTrackId)
{
    public DateTimeOffset? LastPlayedAt => Parse(LastPlayed);
    public DateTimeOffset? AddedAt => Parse(DateAdded);
    static DateTimeOffset? Parse(string value) => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
}

/// <summary>What Discover shows on a given day. The random shelves are the same all day and change with each new deal.</summary>
public sealed record DiscoverPicks(
    AlbumSummary? LastPlayed,
    IReadOnlyList<AlbumSummary> RecentlyPlayed,
    IReadOnlyList<AlbumSummary> NeverPlayed, long NeverPlayedAlbums, long NeverPlayedSongs,
    IReadOnlyList<AlbumSummary> NotHeardInYears, long NotHeardInYearsAlbums,
    IReadOnlyList<AlbumSummary> OnThisDay, long OnThisDayAlbums,
    IReadOnlyList<AlbumSummary> RecentlyAdded)
{
    /// <summary>An album counts as one you know once you've heard at least three of its songs and at least half of it.</summary>
    public static bool WellHeard(AlbumSummary album) => album.PlayedTracks >= 3 && album.PlayedTracks * 2 >= album.Tracks;

    public static DiscoverPicks Choose(IReadOnlyList<AlbumSummary> albums, DateTime today, int neverPlayedDeal = 0, int notHeardDeal = 0, int count = 12)
    {
        var day = today.Date;
        var byRecentPlay = albums.Where(a => a.LastPlayed.Length > 0).OrderByDescending(a => a.LastPlayed, StringComparer.Ordinal).ToList();
        var neverPlayed = albums.Where(a => a.PlayedTracks == 0).ToList();
        var yearsAgo = day.AddYears(-3);
        var notHeard = albums.Where(a => WellHeard(a) && a.LastPlayedAt is { } played && played.ToLocalTime().Date < yearsAgo).ToList();
        var onThisDay = albums.Where(a => a.AddedAt is { } added && added.ToLocalTime() is var local && local.Month == day.Month && local.Day == day.Day && local.Year < day.Year)
            .OrderByDescending(a => a.DateAdded, StringComparer.Ordinal).ToList();
        var recentlyAdded = albums.Where(a => a.DateAdded.Length > 0).OrderByDescending(a => a.DateAdded, StringComparer.Ordinal).Take(count).ToList();
        return new DiscoverPicks(
            byRecentPlay.FirstOrDefault(),
            byRecentPlay.Skip(1).Take(count).ToList(),
            Deal(neverPlayed, day, neverPlayedDeal, 1, count), neverPlayed.Count, albums.Sum(a => a.Tracks - a.PlayedTracks),
            Deal(notHeard, day, notHeardDeal, 2, count), notHeard.Count,
            onThisDay.Take(count).ToList(), onThisDay.Count,
            recentlyAdded);
    }

    /// <summary>A random handful that stays put for the day, so Discover doesn't reshuffle every time it opens; dealing again draws another.</summary>
    static IReadOnlyList<AlbumSummary> Deal(IReadOnlyList<AlbumSummary> pool, DateTime day, int deal, int shelf, int count)
    {
        if (pool.Count <= count) return pool.OrderBy(a => a.Album, StringComparer.CurrentCultureIgnoreCase).ToList();
        // Plain arithmetic rather than HashCode, which changes every time the app starts.
        var random = new Random((int)(((long)day.Year * 400 + day.DayOfYear) * 7919 + deal * 104729L + shelf * 31L) & int.MaxValue);
        var picked = new List<AlbumSummary>(count); var taken = new HashSet<int>();
        while (picked.Count < count) { var index = random.Next(pool.Count); if (taken.Add(index)) picked.Add(pool[index]); }
        return picked;
    }
}
