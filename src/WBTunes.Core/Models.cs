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
    public int BitRateKbps { get; set; }
    public int SampleRate { get; set; }
    public string Location { get; set; } = "";
    public string SourceLocation { get; set; } = "";
    public string Comments { get; set; } = "";
    public int TrackNumber
    {
        get; set;
    }
    public int TrackCount { get; set; }
    public int DiscNumber
    {
        get; set;
    }
    public int DiscCount { get; set; }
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
    public long FileSizeBytes { get; set; }
    public bool Compilation
    {
        get; set;
    }
    public bool Enabled { get; set; } = true;
    /// <summary>One of <see cref="MediaCategories"/>: which library section the track belongs to.</summary>
    public string MediaCategory { get; set; } = MediaCategories.Music;
    public DateTime? DateAdded
    {
        get; set;
    }
    public DateTime? LastPlayed
    {
        get; set;
    }
    /// <summary>Where a live smart playlist's rules place this track. Unlike a playlist position, it isn't a stored occurrence.</summary>
    public long? SmartPlaylistOrder { get; set; }
    public long? PlaylistPosition
    {
        get; set;
    }
    public string Duration => TimeSpan.FromMilliseconds(Math.Max(0, DurationMs)).ToString(DurationMs >= 3600000 ? @"h\:mm\:ss" : @"m\:ss");
}

/// <summary>Library sections. Music views show only music; audiobooks and voice memos have their own sections.</summary>
public static class MediaCategories
{
    public const string Music = "music", Audiobook = "audiobook", VoiceMemo = "voice-memo";
    public static readonly string[] All = { Music, Audiobook, VoiceMemo };
    public static bool IsValid(string? value) => value is Music or Audiobook or VoiceMemo;
    public static string Label(string value) => value switch { Audiobook => "Audiobook", VoiceMemo => "Voice Memo", _ => "Music" };
    /// <summary>The category for a file added from disk: audiobook formats are books, everything else is music.</summary>
    public static string ForNewFile(string location, string kind)
    {
        var extension = Path.GetExtension(location);
        return extension.Equals(".m4b", StringComparison.OrdinalIgnoreCase) || extension.Equals(".aa", StringComparison.OrdinalIgnoreCase) || extension.Equals(".aax", StringComparison.OrdinalIgnoreCase)
            || kind.Contains("audiobook", StringComparison.OrdinalIgnoreCase) || kind.Contains("audible", StringComparison.OrdinalIgnoreCase) ? Audiobook : Music;
    }
}

public sealed class SmartRuleGroup
{
    public string Match { get; set; } = "all";
    public List<SmartRule> Rules { get; set; } = new();
    public List<SmartRuleGroup> Groups { get; set; } = new();
}

public sealed class SmartRule
{
    public string Field { get; set; } = "Title";
    public string Operator { get; set; } = "contains";
    public string Value { get; set; } = "";
    public string SourceLibraryId { get; set; } = "";
}

/// <summary>An iTunes-style "limit to" option. Only random selection is supported; it changes when the store reshuffles.</summary>
public sealed class SmartLimit
{
    public static readonly string[] Units = { "items", "minutes", "hours", "MB", "GB" };
    /// <summary>The orders iTunes offers for choosing which tracks fill a limit.</summary>
    public static readonly (string Value, string Label)[] Selections =
    {
        ("random", "random"), ("album", "album"), ("artist", "artist"), ("genre", "genre"), ("name", "name"),
        ("highestRated", "highest rating"), ("lowestRated", "lowest rating"),
        ("mostRecentlyPlayed", "most recently played"), ("leastRecentlyPlayed", "least recently played"),
        ("mostOftenPlayed", "most often played"), ("leastOftenPlayed", "least often played"),
        ("mostRecentlyAdded", "most recently added"), ("leastRecentlyAdded", "least recently added")
    };
    public string Unit { get; set; } = "items";
    public long Value { get; set; } = 25;
    public string Selection { get; set; } = "random";
    /// <summary>The playlist whose saved random picks apply. Set when its rules are loaded; never stored in them.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public long? OwnerPlaylistId { get; set; }
}

public sealed class TrackQuery
{
    public SmartRuleGroup? RuleGroup { get; set; }
    public SmartLimit? SelectionLimit { get; set; }
    /// <summary>The live smart playlist this query was expanded from. Set when reading; never stored.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public long? SmartPlaylistId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool SmartOrderJoined { get; set; }
    public string Search { get; set; } = "";
    public string SearchField { get; set; } = "All";
    public string? RuleTitle { get; set; }
    public string? RuleArtist { get; set; }
    public string? RuleAlbumArtist { get; set; }
    public string? RuleAlbum { get; set; }
    public string? RuleGenre { get; set; }
    public string? RuleComposer { get; set; }
    public string? RuleGrouping { get; set; }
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
    public List<string> Artists { get; set; } = new();
    public List<string> AlbumArtists { get; set; } = new();
    public List<string> Albums { get; set; } = new();
    public List<string> Genres { get; set; } = new();
    public List<string> Composers { get; set; } = new();
    public List<string> Groupings { get; set; } = new();
    public List<int> Years { get; set; } = new();
    public List<int> TrackNumbers { get; set; } = new();
    public List<int> DiscNumbers { get; set; } = new();
    public List<int> Ratings { get; set; } = new();
    public List<long> PlayCounts { get; set; } = new();
    public List<long> SkipCounts { get; set; } = new();
    public List<int> CompilationStates { get; set; } = new();
    public bool CompilationArtistGroup { get; set; }
    public bool CompilationArtistGroupOnAlbumArtist { get; set; }
    public List<int> EnabledStates { get; set; } = new();
    public List<string> DateAddedDays { get; set; } = new();
    public List<string> LastPlayedDays { get; set; } = new();
    public List<string> Kinds { get; set; } = new();
    public long? PlaylistId
    {
        get; set;
    }
    /// <summary>Limits the query to one of <see cref="MediaCategories"/>; null includes every category.</summary>
    public string? MediaCategory { get; set; }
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
    public int? MaximumRating { get; set; }
    public int? MinimumYear { get; set; }
    public int? MaximumYear { get; set; }
    public long? MinimumPlayCount { get; set; }
    public long? MaximumPlayCount
    {
        get; set;
    }
    public long? MinimumDurationMs { get; set; }
    public long? MaximumDurationMs { get; set; }
    public long? MinimumFileSizeBytes { get; set; }
    public long? MaximumFileSizeBytes { get; set; }
    internal TrackQuery? RequiredRule
    {
        get; set;
    }
}

public sealed record LibrarySummary(long Tracks, long FileSizeBytes, long DurationMs);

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
    public string RawMetadata { get; set; } = "";
    public string SmartQueryJson
    {
        get => SmartRulesJson; set => SmartRulesJson = value;
    }
    /// <summary>True for a live smart playlist that keeps a random selection.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasRandomLimit => SmartRulesJson.Contains("\"SelectionLimit\":{", StringComparison.Ordinal) && System.Text.Json.JsonSerializer.Deserialize<TrackQuery>(SmartRulesJson)?.SelectionLimit?.Selection == "random";
    public override string ToString() => Name;
}

public sealed record ImportProgress(long Tracks, long Playlists, string Message, long BytesRead = 0, long TotalBytes = 0);
public sealed record ImportResult(long Tracks, long Playlists, long Skipped, string LogPath = "");
public sealed record QueueEntry(long TrackId, long? PlaylistPosition);
public sealed record SortTerm(string Field, bool Desc = false);
