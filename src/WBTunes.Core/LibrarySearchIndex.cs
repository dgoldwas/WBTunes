using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace WBTunes.Core;

public readonly record struct SearchRow(long Id, string Title, string Artist, string AlbumArtist, string Album, bool Compilation, long Plays, long DurationMs);
public sealed record ArtistHit(string Name, long Albums, long FirstTrackId, double Score);
public sealed record AlbumHit(string Album, string Owner, bool Compilation, long Songs, long FirstTrackId, double Score);
public sealed record SongHit(long Id, string Title, string Artist, string Album, string Owner, bool Compilation, long DurationMs, long Plays, double Score);
/// <summary>The best matches of each kind, and how many matched in all.</summary>
public sealed record SearchResults(IReadOnlyList<ArtistHit> Artists, long ArtistTotal, IReadOnlyList<AlbumHit> Albums, long AlbumTotal, IReadOnlyList<SongHit> Songs, long SongTotal, TimeSpan Elapsed)
{
    public static readonly SearchResults Empty = new(Array.Empty<ArtistHit>(), 0, Array.Empty<AlbumHit>(), 0, Array.Empty<SongHit>(), 0, TimeSpan.Zero);
}

/// <summary>
/// The whole library held in memory so that a search can answer between two keystrokes. Text is matched with accents
/// removed and case ignored; ASCII text shares its original string, so accents only cost memory where they exist.
/// </summary>
public sealed class LibrarySearchIndex
{
    const double Exact = 1000, Starts = 800, WordStart = 600, Contains = 500, AllWordsInField = 300, AcrossFields = 200, PopularityWeight = 8;

    sealed record Song(long Id, string Title, string TitleKey, string Artist, string ArtistKey, string Album, string AlbumKey, string Owner, bool Compilation, long DurationMs, long Plays);
    sealed class Artist(string name) { public readonly string Name = name, Key = Fold(name); public long Albums, Plays, FirstTrackId = long.MaxValue; }
    sealed class Album(string name, string owner, bool compilation) { public readonly string Name = name, Key = Fold(name), Owner = owner, OwnerKey = Fold(owner); public readonly bool Compilation = compilation; public long Songs, Plays, FirstTrackId = long.MaxValue; }

    readonly Song[] songs;
    readonly Artist[] artists;
    readonly Album[] albums;
    public int SongCount => songs.Length;

    public LibrarySearchIndex(IEnumerable<SearchRow> rows, bool groupCompilations)
    {
        var shared = new Dictionary<string, string>(StringComparer.Ordinal);
        string Share(string text) { if (shared.TryGetValue(text, out var same)) return same; shared[text] = text; return text; }
        var songList = new List<Song>();
        var artistMap = new Dictionary<string, Artist>(StringComparer.OrdinalIgnoreCase);
        var artistAlbums = new Dictionary<string, HashSet<(string, string, bool)>>(StringComparer.OrdinalIgnoreCase);
        var albumMap = new Dictionary<(string, string, bool), Album>(AlbumKeyComparer.Instance);
        foreach (var row in rows)
        {
            var title = row.Title ?? ""; var artist = Share(row.Artist ?? ""); var album = Share(row.Album ?? "");
            var compilation = groupCompilations && row.Compilation;
            var owner = Share(compilation ? "Compilations" : string.IsNullOrWhiteSpace(row.AlbumArtist) ? artist : row.AlbumArtist);
            songList.Add(new Song(row.Id, title, Fold(title), artist, Share(Fold(artist)), album, Share(Fold(album)), owner, compilation, row.DurationMs, row.Plays));
            if (!string.IsNullOrWhiteSpace(artist))
            {
                if (!artistMap.TryGetValue(artist, out var entry)) artistMap[artist] = entry = new Artist(artist);
                entry.Plays += row.Plays; entry.FirstTrackId = Math.Min(entry.FirstTrackId, row.Id);
                if (!string.IsNullOrWhiteSpace(album))
                {
                    if (!artistAlbums.TryGetValue(artist, out var keys)) artistAlbums[artist] = keys = new HashSet<(string, string, bool)>(AlbumKeyComparer.Instance);
                    if (keys.Add((album, owner, compilation))) entry.Albums++;
                }
            }
            if (!string.IsNullOrWhiteSpace(album))
            {
                if (!albumMap.TryGetValue((album, owner, compilation), out var entry)) albumMap[(album, owner, compilation)] = entry = new Album(album, owner, compilation);
                entry.Songs++; entry.Plays += row.Plays; entry.FirstTrackId = Math.Min(entry.FirstTrackId, row.Id);
            }
        }
        songs = songList.ToArray(); artists = artistMap.Values.ToArray(); albums = albumMap.Values.ToArray();
    }

    public SearchResults Search(string text, int artistLimit = 5, int albumLimit = 8, int songLimit = 8, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var timer = Stopwatch.StartNew();
        var phrase = Fold(text ?? "").Trim();
        var words = phrase.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return SearchResults.Empty;
        var artistMatches = artists.Select(x => (Item: x, Score: Score(x.Key, phrase, words, x.Plays))).Where(x => x.Score > 0).ToArray();
        var artistHits = artistMatches
            .OrderByDescending(x => x.Score).ThenBy(x => x.Item.Name, StringComparer.OrdinalIgnoreCase).Take(artistLimit)
            .Select(x => new ArtistHit(x.Item.Name, x.Item.Albums, x.Item.FirstTrackId, x.Score)).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        var albumMatches = albums.Select(x => (Item: x, Score: ScoreAcross(x.Key, phrase, words, x.Plays, x.OwnerKey))).Where(x => x.Score > 0).ToArray();
        var albumHits = albumMatches
            .OrderByDescending(x => x.Score).ThenBy(x => x.Item.Name, StringComparer.OrdinalIgnoreCase).Take(albumLimit)
            .Select(x => new AlbumHit(x.Item.Name, x.Item.Owner, x.Item.Compilation, x.Item.Songs, x.Item.FirstTrackId, x.Score)).ToArray();
        var songHits = TopSongs(phrase, words, songLimit, cancellationToken, out var songTotal);
        return new(artistHits, artistMatches.Length, albumHits, albumMatches.Length, songHits, songTotal, timer.Elapsed);
    }

    SongHit[] TopSongs(string phrase, string[] words, int limit, CancellationToken cancellationToken, out long total)
    {
        long matched = 0;
        // Each thread keeps only its own best few, so a one-letter search costs no more memory than a precise one.
        var best = new ConcurrentBag<(double Score, Song Song)>();
        if (songs.Length > 0)
            Parallel.ForEach(Partitioner.Create(0, songs.Length), new ParallelOptions { CancellationToken = cancellationToken }, range =>
            {
                var top = new PriorityQueue<Song, double>(); long found = 0;
                for (var i = range.Item1; i < range.Item2; i++)
                {
                    if ((i & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                    var song = songs[i];
                    var score = ScoreAcross(song.TitleKey, phrase, words, song.Plays, song.ArtistKey, song.AlbumKey);
                    if (score <= 0) continue;
                    found++;
                    if (top.Count < limit) top.Enqueue(song, score);
                    else if (top.TryPeek(out _, out var worst) && score > worst) top.EnqueueDequeue(song, score);
                }
                Interlocked.Add(ref matched, found);
                while (top.TryDequeue(out var song, out var score)) best.Add((score, song));
            });
        total = matched;
        return best.OrderByDescending(x => x.Score).ThenBy(x => x.Song.Title.Length).ThenBy(x => x.Song.Title, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Song.Id).Take(limit)
            .Select(x => new SongHit(x.Song.Id, x.Song.Title, x.Song.Artist, x.Song.Album, x.Song.Owner, x.Song.Compilation, x.Song.DurationMs, x.Song.Plays, x.Score)).ToArray();
    }

    static double Score(string key, string phrase, string[] words, long plays)
    {
        var score = MatchScore(key, phrase, words);
        return score <= 0 ? 0 : score + Popularity(plays);
    }

    /// <summary>The main field earns the rank, while the others let "beatles abbey" find an album by naming its artist too.
    /// Every song is scored on every keystroke, so the other fields are separate arguments rather than an array to allocate.</summary>
    static double ScoreAcross(string main, string phrase, string[] words, long plays, string other, string another = "")
    {
        var score = MatchScore(main, phrase, words);
        if (score > 0) return score + Popularity(plays);
        foreach (var word in words)
            if (!main.Contains(word, StringComparison.OrdinalIgnoreCase) && !other.Contains(word, StringComparison.OrdinalIgnoreCase) && !another.Contains(word, StringComparison.OrdinalIgnoreCase)) return 0;
        return AcrossFields + Popularity(plays);
    }

    static double MatchScore(string key, string phrase, string[] words)
    {
        var at = key.IndexOf(phrase, StringComparison.OrdinalIgnoreCase);
        if (at == 0) return key.Length == phrase.Length ? Exact : Starts;
        if (at > 0)
        {
            for (; at > 0; at = at + 1 < key.Length ? key.IndexOf(phrase, at + 1, StringComparison.OrdinalIgnoreCase) : -1)
                if (!char.IsLetterOrDigit(key[at - 1])) return WordStart;
            return Contains;
        }
        foreach (var word in words) if (!key.Contains(word, StringComparison.OrdinalIgnoreCase)) return 0;
        return AllWordsInField;
    }

    static double Popularity(long plays) => Math.Log2(1 + Math.Max(0, plays)) * PopularityWeight;

    public static string Fold(string text)
    {
        var ascii = true;
        foreach (var c in text) if (c > 127) { ascii = false; break; }
        if (ascii) return text;
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var folded = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed) if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) folded.Append(c);
        return folded.ToString();
    }

    sealed class AlbumKeyComparer : IEqualityComparer<(string, string, bool)>
    {
        public static readonly AlbumKeyComparer Instance = new();
        public bool Equals((string, string, bool) x, (string, string, bool) y) => x.Item3 == y.Item3 && StringComparer.OrdinalIgnoreCase.Equals(x.Item1, y.Item1) && StringComparer.OrdinalIgnoreCase.Equals(x.Item2, y.Item2);
        public int GetHashCode((string, string, bool) x) => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(x.Item1), StringComparer.OrdinalIgnoreCase.GetHashCode(x.Item2), x.Item3);
    }
}
