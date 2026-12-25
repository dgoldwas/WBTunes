namespace WBTunes.Core;

/// <summary>What Artwork Cleanup last read from a track's file: its embedded cover's size, pixel size, format and content hash.
/// It is current while the file's modified time and length still match. <see cref="Hash"/> is empty when the file has no cover;
/// <see cref="OptimizedBytes"/> is the cover's size once optimized, 0 when it can't be, and -1 when not yet worked out.</summary>
public sealed record ArtworkScanRow(long TrackId, long ModifiedTicks, long FileSize, long PictureBytes, int Width, int Height, string Format, string Hash, long OptimizedBytes);

/// <summary>A local track for Artwork Cleanup, with what was last read from its file, if anything.</summary>
public sealed record ArtworkScanTrack(long Id, string Location, string Album, string AlbumArtist, string Artist, bool Compilation, ArtworkScanRow? Cached);

public sealed partial class LibraryStore
{
    /// <summary>Every track whose file is on this computer, with its saved artwork scan.</summary>
    public IReadOnlyList<ArtworkScanTrack> ReadArtworkScanTracks(CancellationToken cancellationToken = default, IReadOnlyCollection<long>? trackIds = null)
    {
        using var c = Open();
        cancellationToken.ThrowIfCancellationRequested();
        using var cancellation = cancellationToken.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT t.id,t.location,t.album,t.album_artist,t.artist,t.compilation,
                   a.modified_ticks,a.file_size,a.picture_bytes,a.width,a.height,a.format,a.hash,a.optimized_bytes
            FROM tracks t LEFT JOIN artwork_scan a ON a.track_id=t.id
            WHERE t.location<>'' AND t.is_remote=0
            """;
        if (trackIds != null)
        {
            cmd.CommandText += " AND t.id IN (SELECT value FROM json_each($ids))";
            cmd.Parameters.AddWithValue("$ids", System.Text.Json.JsonSerializer.Serialize(trackIds));
        }
        using var r = cmd.ExecuteReader();
        var rows = new List<ArtworkScanTrack>();
        string Text(int column) => r.IsDBNull(column) ? "" : r.GetString(column);
        while (r.Read())
        {
            var id = r.GetInt64(0);
            var cached = r.IsDBNull(6) ? null : new ArtworkScanRow(id, r.GetInt64(6), r.GetInt64(7), r.GetInt64(8), (int)r.GetInt64(9), (int)r.GetInt64(10), Text(11), Text(12), r.GetInt64(13));
            rows.Add(new ArtworkScanTrack(id, Text(1), Text(2), Text(3), Text(4), !r.IsDBNull(5) && r.GetInt64(5) != 0, cached));
        }
        return rows;
    }

    /// <summary>Saves what was read from each file, replacing earlier scans of the same tracks. Tracks removed meanwhile are skipped.</summary>
    public void SaveArtworkScans(IReadOnlyCollection<ArtworkScanRow> rows)
    {
        if (rows.Count == 0) return;
        using var c = Open();
        using var transaction = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "INSERT OR REPLACE INTO artwork_scan SELECT $id,$modified,$size,$bytes,$width,$height,$format,$hash,$optimized WHERE EXISTS(SELECT 1 FROM tracks WHERE id=$id)";
        var p = new[] { "$id", "$modified", "$size", "$bytes", "$width", "$height", "$format", "$hash", "$optimized" }.Select(name => cmd.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter { ParameterName = name })).ToArray();
        foreach (var row in rows)
        {
            p[0].Value = row.TrackId; p[1].Value = row.ModifiedTicks; p[2].Value = row.FileSize; p[3].Value = row.PictureBytes; p[4].Value = row.Width;
            p[5].Value = row.Height; p[6].Value = row.Format; p[7].Value = row.Hash; p[8].Value = row.OptimizedBytes;
            cmd.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <summary>Records a file's new length after its tags were rewritten in place.</summary>
    public void SetTrackFileSize(long trackId, long bytes)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE tracks SET file_size_bytes=$bytes WHERE id=$id AND file_size_bytes<>$bytes";
        cmd.Parameters.AddWithValue("$bytes", bytes); cmd.Parameters.AddWithValue("$id", trackId);
        cmd.ExecuteNonQuery();
    }
}
