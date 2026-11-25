namespace WBTunes.Core;

/// <summary>One track as the DLNA catalog groups it.</summary>
public sealed record DlnaTrackRow(long Id, string Title, string Artist, string AlbumArtist, string Album, string Genre, string Composer, bool Compilation,
    string Category, int DiscNumber, int TrackNumber, int Year, string DateAdded);

/// <summary>A playlist or folder as the DLNA catalog lists it. <see cref="Count"/> counts only servable tracks and is null for live smart playlists.</summary>
public sealed record DlnaPlaylistRow(long Id, string LibraryId, string PersistentId, string Name, string ParentPersistentId, bool IsFolder, bool IsLive, long? Count);

public sealed partial class LibraryStore
{
    /// <summary>Tracks a network player can be given: a file on this computer that isn't copy-protected.</summary>
    internal const string DlnaServable = "t.location<>'' AND t.is_remote=0 AND t.is_protected=0 AND lower(t.location) NOT LIKE '%.m4p'";

    /// <summary>Every servable track's grouping fields, read in one pass for the DLNA catalog.</summary>
    public IReadOnlyList<DlnaTrackRow> ReadDlnaTracks(CancellationToken cancellationToken = default)
    {
        using var c = Open();
        cancellationToken.ThrowIfCancellationRequested();
        using var cancellation = cancellationToken.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT t.id,t.title,t.artist,t.album_artist,t.album,t.genre,t.composer,t.compilation,t.media_category,t.disc_number,t.track_number,t.year,coalesce(t.date_added,'') FROM tracks t WHERE {DlnaServable}";
        using var r = cmd.ExecuteReader();
        var rows = new List<DlnaTrackRow>();
        string Text(int column) => r.IsDBNull(column) ? "" : r.GetString(column);
        int Number(int column) => r.IsDBNull(column) ? 0 : (int)r.GetInt64(column);
        while (r.Read())
            rows.Add(new DlnaTrackRow(r.GetInt64(0), Text(1), Text(2), Text(3), Text(4), Text(5), Text(6), !r.IsDBNull(7) && r.GetInt64(7) != 0, Text(8), Number(9), Number(10), Number(11), Text(12)));
        return rows;
    }

    /// <summary>Every playlist and folder, by name. Unlike <see cref="GetPlaylists"/>, live smart playlists aren't counted, which would read the library once each.</summary>
    public IReadOnlyList<DlnaPlaylistRow> ReadDlnaPlaylists()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT p.id,p.library_id,p.persistent_id,p.name,p.parent_persistent_id,p.is_folder,p.smart_rules_json<>'' AS live,"
            + $"(SELECT count(*) FROM playlist_items pi JOIN tracks t ON t.id=pi.track_id WHERE pi.playlist_id=p.id AND {DlnaServable}) FROM playlists p ORDER BY p.name COLLATE WBTUNES_NOCASE";
        using var r = cmd.ExecuteReader();
        var rows = new List<DlnaPlaylistRow>();
        while (r.Read())
        {
            var live = r.GetInt64(6) != 0;
            rows.Add(new DlnaPlaylistRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5) != 0, live, live ? null : r.GetInt64(7)));
        }
        return rows;
    }

    /// <summary>The tracks with these ids, in the order given; ids with no track are skipped.</summary>
    public IReadOnlyList<Track> GetTracks(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0) return Array.Empty<Track>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {TrackColumns} FROM tracks t WHERE t.id IN (SELECT value FROM json_each($ids))";
        cmd.Parameters.AddWithValue("$ids", System.Text.Json.JsonSerializer.Serialize(ids));
        using var r = cmd.ExecuteReader();
        var read = TrackReader(r);
        var found = new Dictionary<long, Track>();
        while (r.Read()) { var track = read(r); found[track.Id] = track; }
        return ids.Where(found.ContainsKey).Select(id => found[id]).ToList();
    }
}
