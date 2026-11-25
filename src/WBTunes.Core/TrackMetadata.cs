using Microsoft.Data.Sqlite;

namespace WBTunes.Core;

public sealed partial class LibraryStore
{
    private const string UpsertRawMetadata = """
        INSERT INTO track_raw_metadata(track_id,raw_metadata) VALUES($id,$raw)
        ON CONFLICT(track_id) DO UPDATE SET raw_metadata=excluded.raw_metadata WHERE raw_metadata<>excluded.raw_metadata
        """;

    // Use the same SQLite type and coercion rules for existing dictionaries and subsequent imports.
    private static string MetadataAssignments(string json) => $"""
        is_protected=CASE WHEN json_valid({json}) THEN json_type({json},'$.Protected') IS 'true' ELSE 0 END,
        is_remote=CASE WHEN json_valid({json}) THEN coalesce(json_extract({json},'$."Track Type"'),'')='Remote' ELSE 0 END,
        bpm={RawRate(json, "BPM")}
        """;

    private const string LegacyMetadataColumn = "SELECT 1 FROM pragma_table_info('tracks') WHERE name='raw_metadata'";

    private void BackUpLegacyTrackMetadata(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = LegacyMetadataColumn;
        if (cmd.ExecuteScalar() == null) return;
        cmd.CommandText = "SELECT 1 FROM tracks LIMIT 1";
        if (cmd.ExecuteScalar() != null) BackUpBeforeUpgrade(c, DatabasePath, "track-metadata");
    }

    private static void InitializeTrackMetadata(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        using var tx = c.BeginTransaction();
        cmd.Transaction = tx;
        cmd.CommandText = LegacyMetadataColumn;
        bool upgrading = cmd.ExecuteScalar() != null;
        cmd.CommandText = """
            DROP TRIGGER IF EXISTS rs_track_update;
            CREATE TABLE IF NOT EXISTS track_raw_metadata(
              track_id INTEGER PRIMARY KEY REFERENCES tracks(id) ON DELETE CASCADE,raw_metadata TEXT NOT NULL)
            """;
        cmd.ExecuteNonQuery();
        if (upgrading)
        {
            // Install replacement triggers after the copy. Moving bytes must preserve both export generations.
            cmd.CommandText = $"""
                DROP TRIGGER IF EXISTS catalog_track_update;
                DROP TRIGGER IF EXISTS rs_track_catalog_update;
                ALTER TABLE tracks ADD COLUMN is_protected INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE tracks ADD COLUMN is_remote INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE tracks ADD COLUMN bpm INTEGER NOT NULL DEFAULT 0;
                INSERT INTO track_raw_metadata SELECT id,raw_metadata FROM tracks;
                UPDATE tracks SET {MetadataAssignments("raw_metadata")};
                ALTER TABLE tracks DROP COLUMN raw_metadata;
                """;
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = $"""
            CREATE TRIGGER IF NOT EXISTS catalog_track_update AFTER UPDATE OF title,artist,album_artist,album,genre,composer,grouping_name,sort_title,sort_artist,sort_album,sort_album_artist,sort_composer,
              track_number,track_count,disc_number,disc_count,year,rating,duration_ms,file_size_bytes,location,kind,comments,date_added,compilation,enabled,is_protected,is_remote,bpm ON tracks
              BEGIN UPDATE catalog_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS rs_track_catalog_update AFTER UPDATE OF library_id,persistent_id,title,artist,album_artist,album,genre,composer,grouping_name,
                  sort_title,sort_artist,sort_album,sort_album_artist,sort_composer,track_number,track_count,disc_number,disc_count,year,rating,duration_ms,file_size_bytes,
                  location,source_location,kind,comments,date_added,compilation,enabled,locally_edited,edited_fields_json,is_protected,is_remote,bpm,media_category,bit_rate,sample_rate ON tracks
                  BEGIN UPDATE radiostudio_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS track_metadata_insert AFTER INSERT ON track_raw_metadata BEGIN
              UPDATE tracks SET {MetadataAssignments("new.raw_metadata")} WHERE id=new.track_id;
            END;
            CREATE TRIGGER IF NOT EXISTS track_metadata_update AFTER UPDATE OF raw_metadata ON track_raw_metadata BEGIN
              UPDATE tracks SET {MetadataAssignments("new.raw_metadata")} WHERE id=new.track_id;
            END;
            CREATE TRIGGER IF NOT EXISTS track_metadata_delete AFTER DELETE ON track_raw_metadata BEGIN
              UPDATE tracks SET is_protected=0,is_remote=0,bpm=0 WHERE id=old.track_id;
            END;
            """;
        cmd.ExecuteNonQuery();
        tx.Commit();
        if (upgrading)
        {
            // DROP COLUMN rewrites records in place. Repack their pages so table scans benefit immediately.
            cmd.Transaction = null;
            cmd.CommandText = "VACUUM; PRAGMA wal_checkpoint(TRUNCATE)";
            cmd.ExecuteNonQuery();
        }
    }
}
