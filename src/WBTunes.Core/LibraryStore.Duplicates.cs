namespace WBTunes.Core;

/// <summary>Library entries that point at one audio file: the one a merge keeps, and the ones it folds into that.</summary>
public sealed record DuplicateEntry(Track Keep, IReadOnlyList<Track> Others)
{
    public IEnumerable<Track> All => Others.Prepend(Keep);
    /// <summary>The details that aren't the same in every entry. Empty when only play history and dates differ.</summary>
    public IReadOnlyList<string> Differences { get; } = Compare(Keep, Others);

    static IReadOnlyList<string> Compare(Track keep, IReadOnlyList<Track> others)
    {
        (string Name, Func<Track, object> Value)[] details =
        [
            ("title", t => t.Title), ("artist", t => t.Artist), ("album artist", t => t.AlbumArtist), ("album", t => t.Album), ("genre", t => t.Genre), ("composer", t => t.Composer),
            ("grouping", t => t.Grouping), ("track number", t => (t.TrackNumber, t.TrackCount)), ("disc number", t => (t.DiscNumber, t.DiscCount)), ("year", t => t.Year),
            ("rating", t => t.Rating), ("comments", t => t.Comments), ("compilation", t => t.Compilation), ("checked", t => t.Enabled), ("section", t => t.MediaCategory),
            ("sort names", t => (t.SortTitle, t.SortArtist, t.SortAlbum, t.SortAlbumArtist, t.SortComposer)),
        ];
        return details.Where(detail => others.Any(other => !detail.Value(other).Equals(detail.Value(keep)))).Select(detail => detail.Name).ToArray();
    }
}

public sealed partial class LibraryStore
{
    /// <summary>Audio files the library lists more than once. The entry to keep is one edited here if there is one, then the most played, then the oldest.</summary>
    public IReadOnlyList<DuplicateEntry> GetDuplicateEntries()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            SELECT {TrackColumns} FROM tracks t
            WHERE t.location COLLATE NOCASE IN (SELECT location FROM tracks WHERE location<>'' GROUP BY location COLLATE NOCASE HAVING count(*)>1)
            ORDER BY t.locally_edited DESC,t.imported_plays+t.local_plays DESC,t.id
            """;
        using var reader = cmd.ExecuteReader();
        var read = TrackReader(reader);
        var tracks = new List<Track>();
        while (reader.Read()) tracks.Add(read(reader));
        return tracks.GroupBy(track => track.Location, StringComparer.OrdinalIgnoreCase).Select(same => same.ToArray()).Where(same => same.Length > 1)
            .Select(same => new DuplicateEntry(same[0], same[1..]))
            .OrderBy(entry => entry.Keep.Artist, StringComparer.CurrentCultureIgnoreCase).ThenBy(entry => entry.Keep.Album, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.Keep.DiscNumber).ThenBy(entry => entry.Keep.TrackNumber).ToArray();
    }

    /// <summary>Folds each file's extra entries into the one kept: plays and skips are added up, the earliest date added and latest play stay, a missing rating is filled in,
    /// and playlists keep the song wherever either entry was. Audio files aren't touched. Imports recognize a merged entry's identity as the kept song, so it doesn't come back.</summary>
    /// <returns>Each removed entry's id and the id that replaces it. Entries that no longer share a file are skipped.</returns>
    public IReadOnlyDictionary<long, long> MergeDuplicateEntries(IEnumerable<DuplicateEntry> duplicates)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var check = c.CreateCommand(); check.Transaction = tx;
        check.CommandText = "SELECT 1 FROM tracks a JOIN tracks b ON b.location=a.location COLLATE NOCASE WHERE a.id=$keep AND b.id=$other AND a.id<>b.id AND a.location<>''";
        using var merge = c.CreateCommand(); merge.Transaction = tx;
        merge.CommandText = """
            UPDATE tracks AS k SET
                local_plays=k.local_plays+o.imported_plays+o.local_plays,
                skip_count=k.skip_count+o.skip_count,
                last_played=max(coalesce(k.last_played,''),coalesce(o.last_played,'')),
                local_last_played=nullif(max(coalesce(k.local_last_played,''),coalesce(o.local_last_played,'')),''),
                date_added=CASE WHEN coalesce(k.date_added,'')='' OR (coalesce(o.date_added,'')<>'' AND o.date_added<k.date_added) THEN o.date_added ELSE k.date_added END,
                rating=CASE WHEN k.rating=0 THEN o.rating ELSE k.rating END,
                edited_fields_json=CASE WHEN k.rating=0 AND o.rating<>0 AND NOT EXISTS(SELECT 1 FROM json_each(k.edited_fields_json) WHERE value='rating')
                    THEN json_insert(k.edited_fields_json,'$[#]','rating') ELSE k.edited_fields_json END,
                locally_edited=CASE WHEN k.rating=0 AND o.rating<>0 THEN 1 ELSE k.locally_edited END
            FROM tracks AS o WHERE k.id=$keep AND o.id=$other;
            UPDATE playlist_items SET track_id=$keep WHERE track_id=$other;
            UPDATE OR IGNORE smart_limit_picks SET track_id=$keep WHERE track_id=$other;
            UPDATE import_track_aliases SET track_id=$keep WHERE track_id=$other;
            INSERT INTO import_track_aliases(library_id,persistent_id,track_id) SELECT library_id,persistent_id,$keep FROM tracks WHERE id=$other AND library_id<>'local'
                ON CONFLICT(library_id,persistent_id) DO UPDATE SET track_id=excluded.track_id;
            DELETE FROM tracks WHERE id=$other;
            """;
        foreach (var command in new[] { check, merge }) { command.Parameters.AddWithValue("$keep", 0L); command.Parameters.AddWithValue("$other", 0L); }
        var replaced = new Dictionary<long, long>();
        foreach (var duplicate in duplicates)
            foreach (var other in duplicate.Others)
            {
                foreach (var command in new[] { check, merge }) { command.Parameters["$keep"].Value = duplicate.Keep.Id; command.Parameters["$other"].Value = other.Id; }
                if (check.ExecuteScalar() == null) continue;
                merge.ExecuteNonQuery();
                replaced[other.Id] = duplicate.Keep.Id;
            }
        tx.Commit();
        return replaced;
    }
}
