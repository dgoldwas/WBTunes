namespace WBTunes.Core;

public sealed partial class LibraryStore
{
    public long RegisterBatchConversion(string key, Track track)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var id = AddTrack(c, tx, track);
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO settings(key, value)
            SELECT $k, id || ':' || persistent_id FROM tracks WHERE id=$id
            ON CONFLICT(key) DO UPDATE SET value=excluded.value
            """;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        tx.Commit();
        return id;
    }

    public bool TryUpdateTrackLocation(long id, string expectedLocation, string destination)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            UPDATE tracks SET location=$destination,
                source_location=CASE WHEN coalesce(source_location,'')='' THEN location ELSE source_location END,
                locally_edited=1,
                edited_fields_json=CASE WHEN EXISTS (SELECT 1 FROM json_each(tracks.edited_fields_json) WHERE value='location')
                    THEN edited_fields_json ELSE json_insert(edited_fields_json,'$[#]','location') END
            WHERE id=$id AND location=$expected COLLATE NOCASE
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$expected", expectedLocation);
        cmd.Parameters.AddWithValue("$destination", destination);
        return cmd.ExecuteNonQuery() == 1;
    }
}
