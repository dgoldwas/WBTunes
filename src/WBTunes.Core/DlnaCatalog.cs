using System.Globalization;
using System.Text;

namespace WBTunes.Core;

/// <summary>How the catalog groups artists and albums, following the library's own browsing settings.</summary>
public sealed record DlnaCatalogOptions(bool UseAlbumArtists, bool GroupCompilations);

/// <summary>Something a DLNA client can browse: a container or a track.</summary>
public abstract record DlnaObject(string Id, string ParentId, string Title);

/// <summary>A folder in the DLNA tree. <see cref="Class"/> is its UPnP class; <see cref="ArtTrackId"/> is the track whose cover stands for it.</summary>
public sealed record DlnaContainer(string Id, string ParentId, string Title, string Class, int? ChildCount) : DlnaObject(Id, ParentId, Title)
{
    public string Artist { get; init; } = "";
    public string Genre { get; init; } = "";
    public int Year { get; init; }
    public long? ArtTrackId { get; init; }
}

/// <summary>A playable track. In a playlist its id names the playlist entry, so repeats stay distinct.</summary>
public sealed record DlnaItem(string Id, string ParentId, Track Track, long ArtTrackId) : DlnaObject(Id, ParentId, Track.Title);

/// <summary>One page of a Browse answer.</summary>
public sealed record DlnaPage(IReadOnlyList<DlnaObject> Objects, int TotalMatches, uint UpdateId);

/// <summary>The object id names nothing in the catalog (UPnP error 701).</summary>
public sealed class DlnaNoSuchObjectException(string id) : Exception($"No such object: {id}")
{
    public string ObjectId { get; } = id;
}

/// <summary>
/// Maps DLNA object ids onto the library. The tree is Music (Artists, Albums, Genres, Composers, Recently Added), Playlists, and Audiobooks and
/// Voice Memos when the library has any. Ids are stateless (see docs/adr/0001): <c>t&lt;id&gt;</c> for a track; an artist, album, genre or composer
/// is named by its lowest track id (<c>ar</c>, <c>al</c>, <c>ge</c>, <c>co</c>); <c>pl&lt;id&gt;</c> is a playlist or folder and
/// <c>p&lt;playlist&gt;.&lt;position&gt;</c> one of its entries. Lists of more than <see cref="BucketThreshold"/> entries are split into
/// A–Z and # folders (<c>artists.A</c>). The groups are read in one scan, kept in memory and rebuilt when the library's catalog version changes.
/// </summary>
public sealed class DlnaCatalog
{
    public const int BucketThreshold = 500;
    public const int RecentAlbums = 200;
    public const string RootId = "0";
    const string MusicId = "music", ArtistsId = "artists", AlbumsId = "albums", GenresId = "genres", ComposersId = "composers", RecentId = "recent",
        PlaylistsId = "playlists", AudiobooksId = "audiobooks", VoiceMemosId = "voicememos";
    const string StorageFolder = "object.container.storageFolder", AlbumClass = "object.container.album.musicAlbum", ArtistClass = "object.container.person.musicArtist",
        GenreClass = "object.container.genre.musicGenre", PlaylistClass = "object.container.playlistContainer";
    static readonly TimeSpan VersionCheckInterval = TimeSpan.FromSeconds(2);
    static readonly TimeSpan LiveListLifetime = TimeSpan.FromSeconds(30);
    static readonly StringComparer Text = StringComparer.InvariantCultureIgnoreCase;

    readonly LibraryStore store;
    readonly SemaphoreSlim building = new(1, 1);
    DlnaCatalogOptions options;
    volatile Snapshot? current;
    DateTime checkedAt;

    public DlnaCatalog(LibraryStore store, DlnaCatalogOptions options) { this.store = store; this.options = options; }

    /// <summary>Changing how artists and albums are grouped rebuilds the catalog at the next request.</summary>
    public DlnaCatalogOptions Options
    {
        get => options;
        set { if (value == options) return; options = value; checkedAt = DateTime.MinValue; }
    }

    /// <summary>The title of the root container.</summary>
    public string RootTitle { get; set; } = "WBTunes";

    /// <summary>The library's catalog version as clients see it (SystemUpdateID).</summary>
    public uint UpdateId => (uint)(Current().Version & 0xFFFFFFFF);

    /// <summary>Reads the catalog now if it is out of date, so the first client doesn't wait for it.</summary>
    public void Refresh() => Current();

    /// <summary>Whether a track is in the catalog and so may be served.</summary>
    public bool Contains(long trackId) => Current().TrackAlbum.ContainsKey(trackId);

    /// <summary>The object itself (BrowseMetadata).</summary>
    public DlnaPage BrowseMetadata(string id)
    {
        var snapshot = Current();
        return new DlnaPage(new[] { Describe(snapshot, id) }, 1, (uint)(snapshot.Version & 0xFFFFFFFF));
    }

    /// <summary>A page of a container's children (BrowseDirectChildren). A track has no children.</summary>
    public DlnaPage BrowseChildren(string id, int start, int count)
    {
        var snapshot = Current();
        var children = Children(snapshot, id);
        var total = children.Count;
        start = Math.Clamp(start, 0, total);
        count = Math.Clamp(count, 0, total - start);
        return new DlnaPage(children.Materialize(start, count), total, (uint)(snapshot.Version & 0xFFFFFFFF));
    }

    /// <summary>The catalog for the library as it is now; rebuilt when the catalog version or the options have changed.</summary>
    Snapshot Current()
    {
        var snapshot = current;
        if (snapshot != null && snapshot.Options == options && DateTime.UtcNow - checkedAt < VersionCheckInterval) return snapshot;
        var version = store.GetCatalogVersion();
        if (snapshot != null && snapshot.Version == version && snapshot.Options == options) { checkedAt = DateTime.UtcNow; return snapshot; }
        building.Wait();
        try
        {
            snapshot = current;
            if (snapshot != null && snapshot.Version == version && snapshot.Options == options) return snapshot;
            snapshot = Snapshot.Build(store, version, options);
            current = snapshot; checkedAt = DateTime.UtcNow;
            return snapshot;
        }
        finally { building.Release(); }
    }

    // ---- Describing objects ----

    DlnaObject Describe(Snapshot s, string id)
    {
        switch (id)
        {
            case RootId: return new DlnaContainer(RootId, "-1", RootTitle, StorageFolder, RootChildren(s).Count);
            case MusicId: return Folder(MusicId, RootId, "Music", 5);
            case ArtistsId: return Folder(ArtistsId, MusicId, "Artists", ChildCount(s.Artists, g => g.Name));
            case AlbumsId: return Folder(AlbumsId, MusicId, "Albums", ChildCount(s.MusicAlbums, a => a.Title));
            case GenresId: return Folder(GenresId, MusicId, "Genres", ChildCount(s.Genres, g => g.Name));
            case ComposersId: return Folder(ComposersId, MusicId, "Composers", ChildCount(s.Composers, g => g.Name));
            case RecentId: return Folder(RecentId, MusicId, "Recently Added", s.Recent.Count);
            case PlaylistsId: return Folder(PlaylistsId, RootId, "Playlists", s.TopPlaylists.Count);
            case AudiobooksId when s.Books.Count > 0: return Folder(AudiobooksId, RootId, "Audiobooks", ChildCount(s.Books, a => a.Title));
            case VoiceMemosId when s.VoiceMemos.Count > 0: return Folder(VoiceMemosId, RootId, "Voice Memos", s.VoiceMemos.Count);
        }
        if (GroupBucket(s, id) is { } inGroup)
        {
            var count = InBucket(inGroup.Group.Albums, a => a.Title, inGroup.Letter).Count;
            if (count > 0 && inGroup.Group.Albums.Count > BucketThreshold) return Folder(id, GroupId(inGroup.Group), inGroup.Letter, count);
            throw new DlnaNoSuchObjectException(id);
        }
        if (SplitBucket(id) is { } bucket)
        {
            var (list, letter) = bucket;
            var count = list switch
            {
                ArtistsId => InBucket(s.Artists, g => g.Name, letter).Count,
                AlbumsId => InBucket(s.MusicAlbums, a => a.Title, letter).Count,
                GenresId => InBucket(s.Genres, g => g.Name, letter).Count,
                ComposersId => InBucket(s.Composers, g => g.Name, letter).Count,
                AudiobooksId => InBucket(s.Books, a => a.Title, letter).Count,
                _ => 0
            };
            if (count > 0 && BucketsUsed(s, list)) return Folder(id, list, letter, count);
            throw new DlnaNoSuchObjectException(id);
        }
        if (Number(id, "ar") is { } artist && s.ArtistById.TryGetValue(artist, out var artistGroup)) return GroupContainer(s, artistGroup);
        if (Number(id, "ge") is { } genre && s.GenreById.TryGetValue(genre, out var genreGroup)) return GroupContainer(s, genreGroup);
        if (Number(id, "co") is { } composer && s.ComposerById.TryGetValue(composer, out var composerGroup)) return GroupContainer(s, composerGroup);
        if (Number(id, "al") is { } album && s.Albums.TryGetValue(album, out var albumGroup)) return AlbumContainer(s, albumGroup, AlbumParent(s, albumGroup));
        if (Number(id, "pl") is { } playlist && s.Playlists.TryGetValue(playlist, out var node)) return PlaylistContainer(node);
        if (Number(id, "t") is { } trackId && s.TrackAlbum.TryGetValue(trackId, out var albumId) && store.GetTrack(trackId) is { } track)
            return new DlnaItem(id, albumId == 0 ? VoiceMemosId : "al" + albumId, track, ArtOf(s, trackId));
        if (PlaylistEntry(id) is { } named && s.Playlists.TryGetValue(named.Playlist, out var owner) && !owner.Row.IsFolder)
        {
            var (listId, position) = named;
            var entry = Entries(s, owner).FirstOrDefault(e => e.Position == position);
            if (entry.TrackId != 0 && store.GetTrack(entry.TrackId) is { } entryTrack) return new DlnaItem(id, "pl" + listId, entryTrack, ArtOf(s, entry.TrackId));
        }
        throw new DlnaNoSuchObjectException(id);
    }

    ChildList Children(Snapshot s, string id)
    {
        switch (id)
        {
            case RootId: return ChildList.Of(RootChildren(s).Select(child => Describe(s, child)).ToList());
            case MusicId: return ChildList.Of(new[] { ArtistsId, AlbumsId, GenresId, ComposersId, RecentId }.Select(child => Describe(s, child)).ToList());
            case ArtistsId: return GroupList(s, ArtistsId, s.Artists);
            case GenresId: return GroupList(s, GenresId, s.Genres);
            case ComposersId: return GroupList(s, ComposersId, s.Composers);
            case AlbumsId: return AlbumList(s, AlbumsId, s.MusicAlbums);
            case AudiobooksId when s.Books.Count > 0: return AlbumList(s, AudiobooksId, s.Books);
            case RecentId: return ChildList.Lazy(s.Recent.Count, (start, count) => s.Recent.Skip(start).Take(count).Select(a => (DlnaObject)AlbumContainer(s, a, RecentId)).ToList());
            case PlaylistsId: return ChildList.Of(s.TopPlaylists.Select(n => (DlnaObject)PlaylistContainer(n)).ToList());
            case VoiceMemosId when s.VoiceMemos.Count > 0: return Tracks(s, VoiceMemosId, s.VoiceMemos);
        }
        if (GroupBucket(s, id) is { } inGroup)
        {
            var albums = InBucket(inGroup.Group.Albums, a => a.Title, inGroup.Letter);
            if (albums.Count > 0 && inGroup.Group.Albums.Count > BucketThreshold) return ChildList.Of(albums.Select(a => (DlnaObject)AlbumContainer(s, a, id)).ToList());
            throw new DlnaNoSuchObjectException(id);
        }
        if (SplitBucket(id) is { } bucket && BucketsUsed(s, bucket.List))
        {
            var (list, letter) = bucket;
            var children = list switch
            {
                ArtistsId => ChildList.Of(InBucket(s.Artists, g => g.Name, letter).Select(g => (DlnaObject)GroupContainer(s, g)).ToList()),
                GenresId => ChildList.Of(InBucket(s.Genres, g => g.Name, letter).Select(g => (DlnaObject)GroupContainer(s, g)).ToList()),
                ComposersId => ChildList.Of(InBucket(s.Composers, g => g.Name, letter).Select(g => (DlnaObject)GroupContainer(s, g)).ToList()),
                AlbumsId => ChildList.Of(InBucket(s.MusicAlbums, a => a.Title, letter).Select(a => (DlnaObject)AlbumContainer(s, a, id)).ToList()),
                AudiobooksId => ChildList.Of(InBucket(s.Books, a => a.Title, letter).Select(a => (DlnaObject)AlbumContainer(s, a, id)).ToList()),
                _ => null
            };
            if (children is { Count: > 0 }) return children;
            throw new DlnaNoSuchObjectException(id);
        }
        Group? group = null;
        if (Number(id, "ar") is { } artist) s.ArtistById.TryGetValue(artist, out group);
        else if (Number(id, "ge") is { } genre) s.GenreById.TryGetValue(genre, out group);
        else if (Number(id, "co") is { } composer) s.ComposerById.TryGetValue(composer, out group);
        if (group != null)
            return group.Albums.Count > BucketThreshold ? Buckets(id, group.Albums, a => a.Title) : ChildList.Of(group.Albums.Select(a => (DlnaObject)AlbumContainer(s, a, id)).ToList());
        if (Number(id, "al") is { } albumId && s.Albums.TryGetValue(albumId, out var album)) return Tracks(s, id, album.Tracks);
        if (Number(id, "pl") is { } playlistId && s.Playlists.TryGetValue(playlistId, out var node))
        {
            if (node.Row.IsFolder) return ChildList.Of(node.Children.Select(n => (DlnaObject)PlaylistContainer(n)).ToList());
            var entries = Entries(s, node);
            return ChildList.Lazy(entries.Count, (start, count) =>
            {
                var page = entries.Skip(start).Take(count).ToList();
                var tracks = store.GetTracks(page.Select(e => e.TrackId).Distinct().ToList()).ToDictionary(t => t.Id);
                return page.Where(e => tracks.ContainsKey(e.TrackId))
                    .Select(e => (DlnaObject)new DlnaItem($"p{playlistId}.{e.Position.ToString(CultureInfo.InvariantCulture)}", id, tracks[e.TrackId], ArtOf(s, e.TrackId))).ToList();
            });
        }
        // Tracks, and playlist entries, exist but have no children.
        if (Number(id, "t") is { } track && s.TrackAlbum.ContainsKey(track) || PlaylistEntry(id) is { } entry && s.Playlists.ContainsKey(entry.Playlist))
        {
            Describe(s, id);
            return ChildList.Of(Array.Empty<DlnaObject>());
        }
        throw new DlnaNoSuchObjectException(id);
    }

    static List<string> RootChildren(Snapshot s)
    {
        var children = new List<string> { MusicId, PlaylistsId };
        if (s.Books.Count > 0) children.Add(AudiobooksId);
        if (s.VoiceMemos.Count > 0) children.Add(VoiceMemosId);
        return children;
    }

    static DlnaContainer Folder(string id, string parent, string title, int count) => new(id, parent, title, StorageFolder, count);

    DlnaContainer GroupContainer(Snapshot s, Group group)
    {
        var (list, cls) = group.Kind switch { GroupKind.Artist => (s.Artists, ArtistClass), GroupKind.Genre => (s.Genres, GenreClass), _ => (s.Composers, StorageFolder) };
        var listId = group.Kind switch { GroupKind.Artist => ArtistsId, GroupKind.Genre => GenresId, _ => ComposersId };
        var parent = list.Count > BucketThreshold ? listId + "." + Letter(group.Name) : listId;
        return new DlnaContainer(GroupId(group), parent, group.Display, cls, ChildCount(group.Albums, a => a.Title))
        { ArtTrackId = group.Albums.Count > 0 ? group.Albums[0].ArtTrackId : null };
    }

    static DlnaContainer AlbumContainer(Snapshot s, Album album, string parent) =>
        new("al" + album.Id.ToString(CultureInfo.InvariantCulture), parent, album.Display, AlbumClass, album.Tracks.Length)
        { Artist = album.Artist, Genre = album.Genre, Year = album.Year, ArtTrackId = album.ArtTrackId };

    static string AlbumParent(Snapshot s, Album album)
    {
        var (listId, list) = album.Category == MediaCategories.Audiobook ? (AudiobooksId, s.Books) : (AlbumsId, s.MusicAlbums);
        return list.Count > BucketThreshold ? listId + "." + Letter(album.Title) : listId;
    }

    static DlnaContainer PlaylistContainer(PlaylistNode node)
    {
        var id = "pl" + node.Row.Id.ToString(CultureInfo.InvariantCulture);
        var parent = node.Parent == null ? PlaylistsId : "pl" + node.Parent.Row.Id.ToString(CultureInfo.InvariantCulture);
        return node.Row.IsFolder
            ? new DlnaContainer(id, parent, node.Row.Name, StorageFolder, node.Children.Count)
            : new DlnaContainer(id, parent, node.Row.Name, PlaylistClass, node.Row.Count is { } count ? (int)Math.Min(count, int.MaxValue) : null);
    }

    ChildList GroupList(Snapshot s, string listId, IReadOnlyList<Group> groups) =>
        groups.Count > BucketThreshold ? Buckets(listId, groups, g => g.Name) : ChildList.Of(groups.Select(g => (DlnaObject)GroupContainer(s, g)).ToList());

    static ChildList AlbumList(Snapshot s, string listId, IReadOnlyList<Album> albums) =>
        albums.Count > BucketThreshold ? Buckets(listId, albums, a => a.Title)
            : ChildList.Lazy(albums.Count, (start, count) => albums.Skip(start).Take(count).Select(a => (DlnaObject)AlbumContainer(s, a, listId)).ToList());

    /// <summary>The track items of a container; the tracks are read from the library a page at a time.</summary>
    ChildList Tracks(Snapshot s, string parent, IReadOnlyList<long> ids) => ChildList.Lazy(ids.Count, (start, count) =>
        store.GetTracks(ids.Skip(start).Take(count).ToList()).Select(t => (DlnaObject)new DlnaItem("t" + t.Id.ToString(CultureInfo.InvariantCulture), parent, t, ArtOf(s, t.Id))).ToList());

    static long ArtOf(Snapshot s, long trackId) => s.TrackAlbum.TryGetValue(trackId, out var albumId) && albumId != 0 && s.Albums.TryGetValue(albumId, out var album) ? album.ArtTrackId : trackId;

    // ---- A–Z folders ----

    /// <summary>The folder a name is filed under: its first letter without accents, or # for anything else.</summary>
    public static string Letter(string name)
    {
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsWhiteSpace(c)) continue;
            var upper = char.ToUpperInvariant(c);
            return upper is >= 'A' and <= 'Z' ? upper.ToString() : "#";
        }
        return "#";
    }

    /// <summary>How many children a list shows: its entries, or its letter folders once it is long enough to have them.</summary>
    static int ChildCount<T>(IReadOnlyList<T> list, Func<T, string> name) => list.Count > BucketThreshold ? list.Select(x => Letter(name(x))).Distinct().Count() : list.Count;

    static ChildList Buckets<T>(string listId, IReadOnlyList<T> list, Func<T, string> name)
    {
        var counts = list.GroupBy(x => Letter(name(x))).ToDictionary(g => g.Key, g => g.Count());
        var letters = counts.Keys.OrderBy(l => l == "#" ? "" : l, StringComparer.Ordinal).ToList();
        return ChildList.Of(letters.Select(l => (DlnaObject)Folder(listId + "." + l, listId, l, counts[l])).ToList());
    }

    static List<T> InBucket<T>(IReadOnlyList<T> list, Func<T, string> name, string letter) => list.Where(x => Letter(name(x)) == letter).ToList();

    static bool BucketsUsed(Snapshot s, string listId) => listId switch
    {
        ArtistsId => s.Artists.Count > BucketThreshold, AlbumsId => s.MusicAlbums.Count > BucketThreshold, GenresId => s.Genres.Count > BucketThreshold,
        ComposersId => s.Composers.Count > BucketThreshold, AudiobooksId => s.Books.Count > BucketThreshold, _ => false
    };

    static string GroupId(Group group) =>
        (group.Kind switch { GroupKind.Artist => "ar", GroupKind.Genre => "ge", _ => "co" }) + group.Id.ToString(CultureInfo.InvariantCulture);

    /// <summary>The artist, genre or composer and letter a <c>ge&lt;id&gt;.&lt;letter&gt;</c> folder id names: one with over 500 albums is split by album title.</summary>
    static (Group Group, string Letter)? GroupBucket(Snapshot s, string id)
    {
        var dot = id.IndexOf('.');
        if (dot < 3) return null;
        var letter = id[(dot + 1)..];
        if (letter != "#" && !(letter.Length == 1 && letter[0] is >= 'A' and <= 'Z')) return null;
        var owner = id[..dot];
        Group? group = null;
        if (Number(owner, "ar") is { } artist) s.ArtistById.TryGetValue(artist, out group);
        else if (Number(owner, "ge") is { } genre) s.GenreById.TryGetValue(genre, out group);
        else if (Number(owner, "co") is { } composer) s.ComposerById.TryGetValue(composer, out group);
        return group == null ? null : (group, letter);
    }

    static (string List, string Letter)? SplitBucket(string id)
    {
        var dot = id.IndexOf('.');
        if (dot <= 0 || id.StartsWith('p')) return null;
        var list = id[..dot]; var letter = id[(dot + 1)..];
        return list is ArtistsId or AlbumsId or GenresId or ComposersId or AudiobooksId && (letter == "#" || letter.Length == 1 && letter[0] is >= 'A' and <= 'Z') ? (list, letter) : null;
    }

    /// <summary>The number after <paramref name="prefix"/> when the id is exactly that prefix and a positive number in canonical form.</summary>
    static long? Number(string id, string prefix) => id.StartsWith(prefix, StringComparison.Ordinal) ? Digits(id.AsSpan(prefix.Length), allowZero: false) : null;

    static long? Digits(ReadOnlySpan<char> digits, bool allowZero) =>
        digits.Length is > 0 and < 19 && (digits[0] != '0' || allowZero && digits.Length == 1) && long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>The playlist and position a <c>p&lt;playlist&gt;.&lt;position&gt;</c> id names.</summary>
    static (long Playlist, long Position)? PlaylistEntry(string id)
    {
        if (id.Length < 4 || id[0] != 'p' || id[1] == 'l') return null;
        var dot = id.IndexOf('.');
        if (dot < 2) return null;
        return Digits(id.AsSpan(1, dot - 1), allowZero: false) is { } playlist && Digits(id.AsSpan(dot + 1), allowZero: true) is { } position ? (playlist, position) : null;
    }

    // ---- Playlists ----

    /// <summary>A playlist's servable entries, in playlist order with repeats. A live smart playlist's are read again after a short while,
    /// since play counts and dates, which don't change the catalog version, can change them.</summary>
    IReadOnlyList<(long TrackId, long Position)> Entries(Snapshot s, PlaylistNode node)
    {
        lock (node)
        {
            if (node.Entries != null && (!node.Row.IsLive || DateTime.UtcNow - node.ReadAt < LiveListLifetime)) return node.Entries;
            var queue = store.QueryQueue(new TrackQuery { PlaylistId = node.Row.Id, Sorts = new() { new SortTerm("PlaylistOrder") }, Limit = 1000000 });
            var entries = new List<(long, long)>(queue.Count);
            for (var i = 0; i < queue.Count; i++)
                if (s.TrackAlbum.ContainsKey(queue[i].TrackId)) entries.Add((queue[i].TrackId, queue[i].PlaylistPosition ?? i));
            node.Entries = entries; node.ReadAt = DateTime.UtcNow;
            return entries;
        }
    }

    // ---- The in-memory catalog ----

    enum GroupKind { Artist, Genre, Composer }

    sealed class Album(long id, string title, string artist, bool compilation, string category)
    {
        public long Id = id; public string Title = title; public string Artist = artist; public bool Compilation = compilation; public string Category = category;
        public int Year; public string Genre = ""; public string FirstAdded = ""; public long ArtTrackId; public long[] Tracks = Array.Empty<long>();
        public string Display => Title.Trim().Length > 0 ? Title : "Unknown album";
    }

    sealed class Group(GroupKind kind, string name, string display)
    {
        public GroupKind Kind = kind; public string Name = name; public string Display = display; public long Id = long.MaxValue;
        public List<Album> Albums = new();
    }

    sealed class PlaylistNode(DlnaPlaylistRow row)
    {
        public DlnaPlaylistRow Row = row; public PlaylistNode? Parent; public List<PlaylistNode> Children = new();
        public List<(long TrackId, long Position)>? Entries; public DateTime ReadAt;
    }

    /// <summary>A container's children, made a page at a time where reading them all would be slow.</summary>
    sealed class ChildList(int count, Func<int, int, IReadOnlyList<DlnaObject>> page)
    {
        public int Count { get; } = count;
        public IReadOnlyList<DlnaObject> Materialize(int start, int count) => count == 0 ? Array.Empty<DlnaObject>() : page(start, count);
        public static ChildList Of(IReadOnlyList<DlnaObject> all) => new(all.Count, (start, count) => all.Skip(start).Take(count).ToList());
        public static ChildList Lazy(int count, Func<int, int, IReadOnlyList<DlnaObject>> page) => new(count, page);
    }

    sealed class Snapshot
    {
        public long Version; public DlnaCatalogOptions Options = new(false, true);
        public Dictionary<long, Album> Albums = new();
        /// <summary>Each servable track's album id, or 0 for a voice memo.</summary>
        public Dictionary<long, long> TrackAlbum = new();
        public List<Album> MusicAlbums = new(), Recent = new(), Books = new();
        public List<Group> Artists = new(), Genres = new(), Composers = new();
        public Dictionary<long, Group> ArtistById = new(), GenreById = new(), ComposerById = new();
        public List<long> VoiceMemos = new();
        public Dictionary<long, PlaylistNode> Playlists = new();
        public List<PlaylistNode> TopPlaylists = new();

        public static Snapshot Build(LibraryStore store, long version, DlnaCatalogOptions options)
        {
            var s = new Snapshot { Version = version, Options = options };
            var rows = store.ReadDlnaTracks();
            var albums = new Dictionary<(string Category, string Album, string Owner, bool Compilation), (Album Album, List<DlnaTrackRow> Rows)>(new AlbumKeyComparer());
            var artists = new Dictionary<(bool Compilations, string Name), Group>(new GroupKeyComparer());
            var genres = new Dictionary<string, Group>(Text); var composers = new Dictionary<string, Group>(Text);
            var memos = new List<DlnaTrackRow>();
            static void Note(Group group, long trackId, Album album, Dictionary<Group, HashSet<Album>> seen)
            {
                group.Id = Math.Min(group.Id, trackId);
                if (!seen.TryGetValue(group, out var set)) seen[group] = set = new();
                if (set.Add(album)) group.Albums.Add(album);
            }
            var seenAlbums = new Dictionary<Group, HashSet<Album>>();
            foreach (var row in rows)
            {
                if (row.Category == MediaCategories.VoiceMemo) { memos.Add(row); continue; }
                var groupedCompilation = options.GroupCompilations && row.Compilation;
                var owner = groupedCompilation ? "" : row.AlbumArtist.Trim().Length > 0 ? row.AlbumArtist.Trim() : row.Artist;
                var key = (row.Category, row.Album, owner, groupedCompilation);
                if (!albums.TryGetValue(key, out var entry))
                {
                    var shown = groupedCompilation ? (row.AlbumArtist.Trim().Length > 0 ? row.AlbumArtist.Trim() : "Various Artists") : owner.Trim().Length > 0 ? owner : "Unknown artist";
                    entry = (new Album(row.Id, row.Album, shown, groupedCompilation, row.Category), new List<DlnaTrackRow>());
                    albums[key] = entry;
                }
                entry.Rows.Add(row);
                if (row.Category != MediaCategories.Music) continue;
                var album = entry.Album;
                var artistKey = groupedCompilation ? (true, "") : (false, options.UseAlbumArtists ? owner : row.Artist);
                if (!artists.TryGetValue(artistKey, out var artist))
                    artists[artistKey] = artist = new Group(GroupKind.Artist, artistKey.Item2, artistKey.Item1 ? "Compilations" : artistKey.Item2.Trim().Length > 0 ? artistKey.Item2 : "Unknown artist");
                Note(artist, row.Id, album, seenAlbums);
                if (!genres.TryGetValue(row.Genre, out var genre)) genres[row.Genre] = genre = new Group(GroupKind.Genre, row.Genre, row.Genre.Trim().Length > 0 ? row.Genre : "Unknown genre");
                Note(genre, row.Id, album, seenAlbums);
                if (row.Composer.Trim().Length > 0)
                {
                    if (!composers.TryGetValue(row.Composer, out var composer)) composers[row.Composer] = composer = new Group(GroupKind.Composer, row.Composer, row.Composer);
                    Note(composer, row.Id, album, seenAlbums);
                }
            }
            foreach (var (album, albumRows) in albums.Values)
            {
                albumRows.Sort((a, b) => a.DiscNumber != b.DiscNumber ? a.DiscNumber.CompareTo(b.DiscNumber) : a.TrackNumber != b.TrackNumber ? a.TrackNumber.CompareTo(b.TrackNumber)
                    : Text.Compare(a.Title, b.Title) is var byTitle and not 0 ? byTitle : a.Id.CompareTo(b.Id));
                album.Id = albumRows.Min(r => r.Id);
                album.Tracks = albumRows.Select(r => r.Id).ToArray();
                album.ArtTrackId = album.Tracks[0];
                album.Year = albumRows.Max(r => r.Year);
                album.Genre = albumRows.Select(r => r.Genre).FirstOrDefault(g => g.Trim().Length > 0) ?? "";
                album.FirstAdded = albumRows.Select(r => r.DateAdded).Where(d => d.Length > 0).DefaultIfEmpty("").Min(StringComparer.Ordinal)!;
                s.Albums[album.Id] = album;
                foreach (var track in album.Tracks) s.TrackAlbum[track] = album.Id;
                (album.Category == MediaCategories.Audiobook ? s.Books : s.MusicAlbums).Add(album);
            }
            int ByTitle(Album a, Album b) => Text.Compare(a.Title, b.Title) is var t and not 0 ? t : Text.Compare(a.Artist, b.Artist) is var o and not 0 ? o : a.Id.CompareTo(b.Id);
            s.MusicAlbums.Sort(ByTitle); s.Books.Sort(ByTitle);
            s.Recent = s.MusicAlbums.Where(a => a.FirstAdded.Length > 0).OrderByDescending(a => a.FirstAdded, StringComparer.Ordinal).ThenBy(a => a.Id).Take(RecentAlbums).ToList();
            // Named groups first in name order, then the unnamed one; Compilations leads the artists, as in iTunes.
            static List<Group> Ordered(IEnumerable<Group> groups) => groups.OrderBy(g => g.Display == "Compilations" && g.Name == "" ? 0 : g.Name.Trim().Length == 0 ? 2 : 1)
                .ThenBy(g => g.Name, Text).ThenBy(g => g.Id).ToList();
            s.Artists = Ordered(artists.Values); s.Genres = Ordered(genres.Values); s.Composers = Ordered(composers.Values);
            foreach (var group in s.Artists.Concat(s.Genres).Concat(s.Composers)) group.Albums.Sort(ByTitle);
            s.ArtistById = s.Artists.ToDictionary(g => g.Id); s.GenreById = s.Genres.ToDictionary(g => g.Id); s.ComposerById = s.Composers.ToDictionary(g => g.Id);
            foreach (var memo in memos.OrderByDescending(m => m.DateAdded, StringComparer.Ordinal).ThenByDescending(m => m.Id)) { s.VoiceMemos.Add(memo.Id); s.TrackAlbum[memo.Id] = 0; }

            var playlists = store.ReadDlnaPlaylists();
            var nodes = playlists.ToDictionary(p => p.Id, p => new PlaylistNode(p));
            foreach (var node in playlists.Select(p => nodes[p.Id]))
            {
                // A playlist sits in the folder with its parent's persistent id, preferring one from its own library, as the sidebar does; a loop puts it at the top.
                var parents = playlists.Where(p => p.IsFolder && p.PersistentId == node.Row.ParentPersistentId && p.Id != node.Row.Id).ToList();
                var parent = node.Row.ParentPersistentId.Length == 0 ? null : parents.FirstOrDefault(p => p.LibraryId == node.Row.LibraryId) ?? (parents.Count == 1 ? parents[0] : null);
                var visited = new HashSet<long> { node.Row.Id };
                for (var check = parent; check != null;)
                {
                    if (!visited.Add(check.Id)) { parent = null; break; }
                    var current = check;
                    check = playlists.FirstOrDefault(p => p.IsFolder && p.LibraryId == current.LibraryId && p.PersistentId == current.ParentPersistentId && current.ParentPersistentId.Length > 0);
                }
                if (parent != null) { node.Parent = nodes[parent.Id]; node.Parent.Children.Add(node); }
                else s.TopPlaylists.Add(node);
            }
            s.Playlists = nodes;
            return s;
        }
    }

    sealed class AlbumKeyComparer : IEqualityComparer<(string Category, string Album, string Owner, bool Compilation)>
    {
        public bool Equals((string Category, string Album, string Owner, bool Compilation) x, (string Category, string Album, string Owner, bool Compilation) y) =>
            x.Compilation == y.Compilation && x.Category == y.Category && Text.Equals(x.Album, y.Album) && Text.Equals(x.Owner, y.Owner);
        public int GetHashCode((string Category, string Album, string Owner, bool Compilation) x) =>
            HashCode.Combine(x.Category, Text.GetHashCode(x.Album), Text.GetHashCode(x.Owner), x.Compilation);
    }

    sealed class GroupKeyComparer : IEqualityComparer<(bool Compilations, string Name)>
    {
        public bool Equals((bool Compilations, string Name) x, (bool Compilations, string Name) y) => x.Compilations == y.Compilations && Text.Equals(x.Name, y.Name);
        public int GetHashCode((bool Compilations, string Name) x) => HashCode.Combine(x.Compilations, Text.GetHashCode(x.Name));
    }
}
