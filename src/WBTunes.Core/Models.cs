namespace WBTunes.Core;

public sealed class Track
{
    public long Id
    {
        get; set;
    }
    public string PersistentId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Genre { get; set; } = "";
    public string Composer { get; set; } = "";
    public string Grouping { get; set; } = "";
    public string SortTitle { get; set; } = "";
    public string SortArtist { get; set; } = "";
    public string SortAlbum { get; set; } = "";
    public string SortAlbumArtist { get; set; } = "";
    public string SortComposer { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Location { get; set; } = "";
    public string Comments { get; set; } = "";
    public int TrackNumber
    {
        get; set;
    }
    public int DiscNumber
    {
        get; set;
    }
    public int Year
    {
        get; set;
    }
    public int Rating
    {
        get; set;
    }
    public long PlayCount
    {
        get; set;
    }
    public long SkipCount
    {
        get; set;
    }
    public long DurationMs
    {
        get; set;
    }
    public bool Compilation
    {
        get; set;
    }
    public bool Enabled { get; set; } = true;
    public DateTime? DateAdded
    {
        get; set;
    }
    public DateTime? LastPlayed
    {
        get; set;
    }
    public long? PlaylistPosition
    {
        get; set;
    }
    public string Duration => TimeSpan.FromMilliseconds(Math.Max(0, DurationMs)).ToString(DurationMs >= 3600000 ? @"h\:mm\:ss" : @"m\:ss");
}

public sealed class TrackQuery
{
    public string Search { get; set; } = "";
    public string? Artist
    {
        get; set;
    }
    public string? AlbumArtist
    {
        get; set;
    }
    public string? Album
    {
        get; set;
    }
    public string? Genre
    {
        get; set;
    }
    public string? Composer
    {
        get; set;
    }
    public string? Grouping
    {
        get; set;
    }
    public long? PlaylistId
    {
        get; set;
    }
    public string SortBy { get; set; } = "Title";
    public bool Desc
    {
        get; set;
    }
    public List<SortTerm> Sorts { get; set; } = new();
    public int Limit { get; set; } = 500;
    public int Offset
    {
        get; set;
    }
    public int? MinimumRating
    {
        get; set;
    }
    public long? MaximumPlayCount
    {
        get; set;
    }
    internal TrackQuery? RequiredRule
    {
        get; set;
    }
}

public sealed class Playlist
{
    public long Id
    {
        get; set;
    }
    public string PersistentId { get; set; } = "";
    public string LibraryId { get; set; } = "";
    public string Name { get; set; } = "";
    public string ParentPersistentId { get; set; } = "";
    public bool IsFolder
    {
        get; set;
    }
    public bool IsSmart
    {
        get; set;
    }
    public bool IsImported
    {
        get; set;
    }
    public long Count
    {
        get; set;
    }
    public string SmartRulesJson { get; set; } = "";
    public string SmartQueryJson
    {
        get => SmartRulesJson; set => SmartRulesJson = value;
    }
    public override string ToString() => Name;
}

public sealed record ImportProgress(long Tracks, long Playlists, string Message);
public sealed record ImportResult(long Tracks, long Playlists, long Skipped);
public sealed record QueueEntry(long TrackId, long? PlaylistPosition);
public sealed record SortTerm(string Field, bool Desc = false);
