using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text.Json;

namespace WBTunes.Core;

/// <summary>Each operation opens its own connection. Writers are atomic; readers use WAL snapshots.</summary>
public sealed partial class LibraryStore
{
    private readonly string connectionString;
    /// <summary>A rate as the bit_rate and sample_rate columns hold it: the value under <paramref name="key"/> in the raw iTunes JSON, or zero.</summary>
    private static string RawRate(string json, string key) => $"CASE WHEN json_valid({json}) THEN coalesce(CAST(json_extract({json},'$.\"{key}\"') AS INTEGER),0) ELSE 0 END";
    private static readonly Dictionary<string, string> Fields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Id"] = "id",
        ["Title"] = "title",
        ["Artist"] = "artist",
        ["AlbumArtist"] = "album_artist",
        ["Album"] = "album",
        ["Genre"] = "genre",
        ["Composer"] = "composer",
        ["Grouping"] = "grouping_name",
        ["SortTitle"] = "sort_title",
        ["SortArtist"] = "sort_artist",
        ["SortAlbum"] = "sort_album",
        ["SortAlbumArtist"] = "sort_album_artist",
        ["SortComposer"] = "sort_composer",
        ["SkipCount"] = "skip_count",
        ["Compilation"] = "compilation",
        ["Enabled"] = "enabled",
        ["TrackNumber"] = "track_number",
        ["DiscNumber"] = "disc_number",
        ["Year"] = "year",
        ["Rating"] = "rating",
        ["PlayCount"] = "(t.imported_plays+t.local_plays)",
        ["DurationMs"] = "duration_ms",
        ["FileSizeBytes"] = "file_size_bytes",
        ["Location"] = "location",
        ["Kind"] = "kind",
        ["BitRate"] = "t.bit_rate",
        ["SampleRate"] = "t.sample_rate",
        ["DateAdded"] = "date_added",
        ["LastPlayed"] = "max(coalesce(t.last_played,''),coalesce(t.local_last_played,''))"
    };
    public string DatabasePath
    {
        get;
    }
    public LibraryStore(string dbPath)
    {
        DatabasePath = Path.GetFullPath(dbPath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = DatabasePath, Mode = SqliteOpenMode.ReadWriteCreate, DefaultTimeout = 60 }.ToString();
        using var c = Open();
        BackUpLegacyTrackMetadata(c);
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS tracks(
              id INTEGER PRIMARY KEY, library_id TEXT NOT NULL, persistent_id TEXT NOT NULL,
              title TEXT NOT NULL DEFAULT '',artist TEXT NOT NULL DEFAULT '',album_artist TEXT NOT NULL DEFAULT '',album TEXT NOT NULL DEFAULT '',
              genre TEXT NOT NULL DEFAULT '',composer TEXT NOT NULL DEFAULT '',grouping_name TEXT NOT NULL DEFAULT '',
              sort_title TEXT NOT NULL DEFAULT '',sort_artist TEXT NOT NULL DEFAULT '',sort_album TEXT NOT NULL DEFAULT '',
              sort_album_artist TEXT NOT NULL DEFAULT '',sort_composer TEXT NOT NULL DEFAULT '',
              track_number INTEGER NOT NULL DEFAULT 0,track_count INTEGER NOT NULL DEFAULT 0,disc_number INTEGER NOT NULL DEFAULT 0,disc_count INTEGER NOT NULL DEFAULT 0,year INTEGER NOT NULL DEFAULT 0,rating INTEGER NOT NULL DEFAULT 0,
              imported_plays INTEGER NOT NULL DEFAULT 0,local_plays INTEGER NOT NULL DEFAULT 0,skip_count INTEGER NOT NULL DEFAULT 0,
              duration_ms INTEGER NOT NULL DEFAULT 0,file_size_bytes INTEGER NOT NULL DEFAULT 0,location TEXT NOT NULL DEFAULT '',source_location TEXT NOT NULL DEFAULT '',kind TEXT NOT NULL DEFAULT '',comments TEXT NOT NULL DEFAULT '',
              date_added TEXT,last_played TEXT,local_last_played TEXT,compilation INTEGER NOT NULL DEFAULT 0,enabled INTEGER NOT NULL DEFAULT 1,
              locally_edited INTEGER NOT NULL DEFAULT 0,edited_fields_json TEXT NOT NULL DEFAULT '[]',is_protected INTEGER NOT NULL DEFAULT 0,is_remote INTEGER NOT NULL DEFAULT 0,bpm INTEGER NOT NULL DEFAULT 0,UNIQUE(library_id,persistent_id));
            CREATE INDEX IF NOT EXISTS tracks_artist ON tracks(artist COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS tracks_album_artist ON tracks(album_artist COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS tracks_album ON tracks(album COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS tracks_genre ON tracks(genre COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS tracks_composer ON tracks(composer COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS tracks_grouping ON tracks(grouping_name COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS tracks_title ON tracks(title COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS tracks_location ON tracks(location COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS tracks_year_rating ON tracks(year,rating);
            CREATE INDEX IF NOT EXISTS tracks_disc_track ON tracks(disc_number,track_number);
            CREATE INDEX IF NOT EXISTS tracks_date_added ON tracks(date_added);
            CREATE TABLE IF NOT EXISTS import_track_aliases(library_id TEXT NOT NULL,persistent_id TEXT NOT NULL,track_id INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,PRIMARY KEY(library_id,persistent_id));
            CREATE TABLE IF NOT EXISTS playlists(id INTEGER PRIMARY KEY,library_id TEXT NOT NULL,persistent_id TEXT NOT NULL,name TEXT NOT NULL,
              parent_persistent_id TEXT NOT NULL DEFAULT '',is_folder INTEGER NOT NULL DEFAULT 0,is_smart INTEGER NOT NULL DEFAULT 0,
              smart_rules_json TEXT NOT NULL DEFAULT '',raw_metadata TEXT NOT NULL DEFAULT '{}',locally_edited INTEGER NOT NULL DEFAULT 0,
              UNIQUE(library_id,persistent_id));
            CREATE TABLE IF NOT EXISTS smart_limit_seeds(playlist_id INTEGER PRIMARY KEY REFERENCES playlists(id) ON DELETE CASCADE,seed INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS smart_limit_picks(playlist_id INTEGER NOT NULL REFERENCES playlists(id) ON DELETE CASCADE,track_id INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,position INTEGER NOT NULL,PRIMARY KEY(playlist_id,track_id)) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS smart_limit_picks_track ON smart_limit_picks(track_id);
            CREATE TABLE IF NOT EXISTS playlist_items(playlist_id INTEGER NOT NULL REFERENCES playlists(id) ON DELETE CASCADE,
              position INTEGER NOT NULL,track_id INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,PRIMARY KEY(playlist_id,position));
            CREATE INDEX IF NOT EXISTS playlist_track ON playlist_items(track_id);
            CREATE TABLE IF NOT EXISTS deleted_tracks(library_id TEXT NOT NULL,persistent_id TEXT NOT NULL,PRIMARY KEY(library_id,persistent_id));
            CREATE TABLE IF NOT EXISTS deleted_playlists(library_id TEXT NOT NULL,persistent_id TEXT NOT NULL,PRIMARY KEY(library_id,persistent_id));
            CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY,value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS artwork_scan(track_id INTEGER PRIMARY KEY REFERENCES tracks(id) ON DELETE CASCADE,modified_ticks INTEGER NOT NULL,file_size INTEGER NOT NULL,picture_bytes INTEGER NOT NULL,width INTEGER NOT NULL,height INTEGER NOT NULL,format TEXT NOT NULL,hash TEXT NOT NULL,optimized_bytes INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS export_track_ids(track_id INTEGER PRIMARY KEY REFERENCES tracks(id) ON DELETE CASCADE, export_id TEXT NOT NULL UNIQUE);
            CREATE TABLE IF NOT EXISTS export_playlist_ids(playlist_id INTEGER PRIMARY KEY REFERENCES playlists(id) ON DELETE CASCADE, export_id TEXT NOT NULL UNIQUE);
            CREATE TABLE IF NOT EXISTS export_retired_ids(kind TEXT NOT NULL,export_id TEXT NOT NULL,PRIMARY KEY(kind,export_id));
            CREATE TRIGGER IF NOT EXISTS rs_retire_track BEFORE DELETE ON tracks BEGIN INSERT OR IGNORE INTO export_retired_ids SELECT 'track',export_id FROM export_track_ids WHERE track_id=old.id; END;
            CREATE TRIGGER IF NOT EXISTS rs_retire_playlist BEFORE DELETE ON playlists BEGIN INSERT OR IGNORE INTO export_retired_ids SELECT 'playlist',export_id FROM export_playlist_ids WHERE playlist_id=old.id; END;
            CREATE TABLE IF NOT EXISTS radiostudio_receipts(event_id TEXT PRIMARY KEY, payload TEXT NOT NULL, result TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS radiostudio_exports(xml_path TEXT PRIMARY KEY COLLATE NOCASE, library_id TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS radiostudio_generation(id INTEGER PRIMARY KEY CHECK(id=1), value INTEGER NOT NULL);
            INSERT OR IGNORE INTO radiostudio_generation VALUES(1,0);
            CREATE TRIGGER IF NOT EXISTS rs_track_insert AFTER INSERT ON tracks BEGIN UPDATE radiostudio_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS rs_track_delete AFTER DELETE ON tracks BEGIN UPDATE radiostudio_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS rs_playlist_insert AFTER INSERT ON playlists BEGIN UPDATE radiostudio_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS rs_playlist_update AFTER UPDATE ON playlists BEGIN UPDATE radiostudio_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS rs_playlist_delete AFTER DELETE ON playlists BEGIN UPDATE radiostudio_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS rs_item_insert AFTER INSERT ON playlist_items BEGIN UPDATE radiostudio_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS rs_item_update AFTER UPDATE ON playlist_items BEGIN UPDATE radiostudio_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS rs_item_delete AFTER DELETE ON playlist_items BEGIN UPDATE radiostudio_generation SET value=value+1 WHERE id=1; END;
            CREATE TABLE IF NOT EXISTS catalog_generation(id INTEGER PRIMARY KEY CHECK(id=1), value INTEGER NOT NULL);
            INSERT OR IGNORE INTO catalog_generation VALUES(1,0);
            CREATE TRIGGER IF NOT EXISTS catalog_track_insert AFTER INSERT ON tracks BEGIN UPDATE catalog_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS catalog_track_delete AFTER DELETE ON tracks BEGIN UPDATE catalog_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS catalog_playlist_insert AFTER INSERT ON playlists BEGIN UPDATE catalog_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS catalog_playlist_update AFTER UPDATE ON playlists BEGIN UPDATE catalog_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS catalog_playlist_delete AFTER DELETE ON playlists BEGIN UPDATE catalog_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS catalog_item_insert AFTER INSERT ON playlist_items BEGIN UPDATE catalog_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS catalog_item_update AFTER UPDATE ON playlist_items BEGIN UPDATE catalog_generation SET value=value+1 WHERE id=1; END;
            CREATE TRIGGER IF NOT EXISTS catalog_item_delete AFTER DELETE ON playlist_items BEGIN UPDATE catalog_generation SET value=value+1 WHERE id=1; END;
            """;
        cmd.ExecuteNonQuery();
        InitializeTrackMetadata(c);
        MigrateTrackCounts(c);
        MigrateTrackSorting(c);
        MigrateEditedFields(c);
        MigrateMediaCategory(c, DatabasePath);
        MigrateAudioRates(c);
        InitializeViewVersions(c);
        // Only rows this would actually change: update triggers fire even for no-op updates, which marked the library changed on every launch.
        // The kind index lets both checks read Kind alone instead of scanning the whole table at every launch.
        using (var kindMigration = c.CreateCommand())
        {
            kindMigration.CommandText = """
                CREATE INDEX IF NOT EXISTS tracks_kind ON tracks(kind);
                UPDATE tracks SET kind = CASE
                  WHEN kind LIKE '% · %' THEN coalesce((SELECT CASE WHEN json_valid(raw_metadata) THEN nullif(CAST(json_extract(raw_metadata,'$.Kind') AS TEXT),'') END
                    FROM track_raw_metadata WHERE track_id=tracks.id),substr(kind, 1, instr(kind, ' · ') - 1))
                  WHEN lower(location) LIKE '%.flac' THEN 'FLAC audio file'
                  WHEN lower(location) LIKE '%.mp3' THEN 'MPEG audio file'
                  WHEN lower(location) LIKE '%.m4a' THEN 'M4A audio file'
                  WHEN lower(location) LIKE '%.aac' THEN 'AAC audio file'
                  WHEN lower(location) LIKE '%.wav' THEN 'WAV audio file'
                  WHEN lower(location) LIKE '%.aif' OR lower(location) LIKE '%.aiff' THEN 'AIFF audio file'
                  WHEN lower(location) LIKE '%.wma' THEN 'WMA audio file'
                  WHEN lower(location) LIKE '%.ogg' THEN 'Ogg audio file'
                  WHEN lower(location) LIKE '%.opus' THEN 'Opus audio file'
                  ELSE kind END
                WHERE id IN (SELECT id FROM tracks WHERE kind = '' OR kind LIKE '% Â· %') AND ((kind = '' AND (lower(location) LIKE '%.flac' OR lower(location) LIKE '%.mp3' OR lower(location) LIKE '%.m4a' OR lower(location) LIKE '%.aac' OR lower(location) LIKE '%.wav'
                    OR lower(location) LIKE '%.aif' OR lower(location) LIKE '%.aiff' OR lower(location) LIKE '%.wma' OR lower(location) LIKE '%.ogg' OR lower(location) LIKE '%.opus'))
                  OR (kind LIKE '% Â· %' AND (kind LIKE '%kHz%' OR kind LIKE '%kbps%' OR kind LIKE '%-bit%')));
                -- Songs added before Kind used iTunes' wording. An .m4a labelled only by its filename could be AAC or Apple Lossless, so it doesn't claim either.
                UPDATE tracks SET kind = CASE kind
                  WHEN 'MP3' THEN 'MPEG audio file'
                  WHEN 'Audio' THEN 'Audio file'
                  WHEN 'AAC / M4A' THEN CASE WHEN lower(location) LIKE '%.aac' THEN 'AAC audio file' ELSE 'M4A audio file' END
                  ELSE kind || ' audio file' END
                WHERE kind IN ('MP3','Audio','AAC / M4A','AAC','Apple Lossless','FLAC','Ogg','Ogg Vorbis','Opus','WMA','WAV','AIFF','AIF','MP2','M4A','M4B','M4P','OGG','OPUS','APE','WV','MPC','MKA','AC3');
                """;
            kindMigration.ExecuteNonQuery();
        }
        using var sizeMigration = c.CreateCommand();
        sizeMigration.CommandText = "PRAGMA table_info(tracks)";
        var hasFileSize = false;
        using (var reader = sizeMigration.ExecuteReader())
            while (reader.Read()) if (reader.GetString(1) == "file_size_bytes") hasFileSize = true;
        if (!hasFileSize) { using var tx = c.BeginTransaction(); sizeMigration.Transaction = tx; sizeMigration.CommandText = "ALTER TABLE tracks ADD COLUMN file_size_bytes INTEGER NOT NULL DEFAULT 0"; sizeMigration.ExecuteNonQuery(); sizeMigration.CommandText = "UPDATE tracks SET file_size_bytes=CASE WHEN json_valid(raw_metadata) THEN coalesce(CAST(json_extract(raw_metadata,'$.Size') AS INTEGER),0) ELSE 0 END FROM track_raw_metadata WHERE track_id=tracks.id"; sizeMigration.ExecuteNonQuery(); tx.Commit(); }
        using (var trackColumns = c.CreateCommand())
        {
            trackColumns.CommandText = "PRAGMA table_info(tracks)";
            var hasSourceLocation = false;
            using (var reader = trackColumns.ExecuteReader()) while (reader.Read()) if (reader.GetString(1) == "source_location") hasSourceLocation = true;
            if (!hasSourceLocation) { using var tx = c.BeginTransaction(); trackColumns.Transaction = tx; trackColumns.CommandText = "ALTER TABLE tracks ADD COLUMN source_location TEXT NOT NULL DEFAULT ''"; trackColumns.ExecuteNonQuery(); tx.Commit(); }
        }
        using (var trackIndexes = c.CreateCommand()) { trackIndexes.CommandText = "CREATE INDEX IF NOT EXISTS tracks_file_size ON tracks(file_size_bytes); CREATE INDEX IF NOT EXISTS tracks_summary ON tracks(file_size_bytes,duration_ms); CREATE INDEX IF NOT EXISTS tracks_effective_album_artist ON tracks(coalesce(nullif(trim(album_artist),''),artist) COLLATE NOCASE); CREATE INDEX IF NOT EXISTS tracks_duration ON tracks(duration_ms); CREATE INDEX IF NOT EXISTS tracks_rating ON tracks(rating); CREATE INDEX IF NOT EXISTS tracks_total_plays ON tracks(imported_plays+local_plays); CREATE INDEX IF NOT EXISTS tracks_source_location ON tracks(source_location COLLATE NOCASE) WHERE source_location<>''"; trackIndexes.ExecuteNonQuery(); }
        InitializeSearchIndex(c);
        using (var sorts = c.CreateCommand()) { sorts.CommandText = "CREATE INDEX IF NOT EXISTS tracks_sort_title ON tracks(coalesce(nullif(sort_title,''),title) COLLATE WBTUNES_NOCASE,disc_number,track_number,id); CREATE INDEX IF NOT EXISTS tracks_sort_artist ON tracks(coalesce(nullif(sort_artist,''),artist) COLLATE WBTUNES_NOCASE,disc_number,track_number,id); DROP INDEX IF EXISTS tracks_sort_album; CREATE INDEX IF NOT EXISTS tracks_sort_album_owner ON tracks(coalesce(nullif(sort_album,''),album) COLLATE WBTUNES_NOCASE," + AlbumOwnerSortIndexed + " COLLATE WBTUNES_NOCASE,disc_number,track_number,id); CREATE INDEX IF NOT EXISTS tracks_sort_album_artist_album ON tracks(coalesce(nullif(sort_album_artist,''),album_artist) COLLATE WBTUNES_NOCASE,coalesce(nullif(sort_album,''),album) COLLATE WBTUNES_NOCASE," + AlbumOwnerSortIndexed + " COLLATE WBTUNES_NOCASE,disc_number,track_number,id);"; sorts.ExecuteNonQuery(); }
    }
    private static void InitializeSearchIndex(SqliteConnection c)
    {
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='tracks_search'";
        var exists = cmd.ExecuteScalar() != null;
        cmd.CommandText = """
            CREATE VIRTUAL TABLE IF NOT EXISTS tracks_search USING fts5(title,artist,album_artist,album,genre,composer,grouping_name,comments,location,kind,sort_title,sort_artist,sort_album_artist,sort_album,sort_composer,content='tracks',content_rowid='id',tokenize='trigram');
            CREATE TRIGGER IF NOT EXISTS tracks_search_insert AFTER INSERT ON tracks BEGIN INSERT INTO tracks_search(rowid,title,artist,album_artist,album,genre,composer,grouping_name,comments,location,kind,sort_title,sort_artist,sort_album_artist,sort_album,sort_composer) VALUES(new.id,new.title,new.artist,new.album_artist,new.album,new.genre,new.composer,new.grouping_name,new.comments,new.location,new.kind,new.sort_title,new.sort_artist,new.sort_album_artist,new.sort_album,new.sort_composer); END;
            CREATE TRIGGER IF NOT EXISTS tracks_search_delete AFTER DELETE ON tracks BEGIN INSERT INTO tracks_search(tracks_search,rowid,title,artist,album_artist,album,genre,composer,grouping_name,comments,location,kind,sort_title,sort_artist,sort_album_artist,sort_album,sort_composer) VALUES('delete',old.id,old.title,old.artist,old.album_artist,old.album,old.genre,old.composer,old.grouping_name,old.comments,old.location,old.kind,old.sort_title,old.sort_artist,old.sort_album_artist,old.sort_album,old.sort_composer); END;
            CREATE TRIGGER IF NOT EXISTS tracks_search_update AFTER UPDATE OF title,artist,album_artist,album,genre,composer,grouping_name,comments,location,kind,sort_title,sort_artist,sort_album_artist,sort_album,sort_composer ON tracks BEGIN
              INSERT INTO tracks_search(tracks_search,rowid,title,artist,album_artist,album,genre,composer,grouping_name,comments,location,kind,sort_title,sort_artist,sort_album_artist,sort_album,sort_composer) VALUES('delete',old.id,old.title,old.artist,old.album_artist,old.album,old.genre,old.composer,old.grouping_name,old.comments,old.location,old.kind,old.sort_title,old.sort_artist,old.sort_album_artist,old.sort_album,old.sort_composer);
              INSERT INTO tracks_search(rowid,title,artist,album_artist,album,genre,composer,grouping_name,comments,location,kind,sort_title,sort_artist,sort_album_artist,sort_album,sort_composer) VALUES(new.id,new.title,new.artist,new.album_artist,new.album,new.genre,new.composer,new.grouping_name,new.comments,new.location,new.kind,new.sort_title,new.sort_artist,new.sort_album_artist,new.sort_album,new.sort_composer);
            END;
            """; cmd.ExecuteNonQuery();
        if (!exists) { cmd.CommandText = "INSERT INTO tracks_search(tracks_search) VALUES('rebuild')"; cmd.ExecuteNonQuery(); }
        tx.Commit();
    }
    private static void MigrateEditedFields(SqliteConnection c)
    {
        using var cmd = c.CreateCommand(); cmd.CommandText = "PRAGMA table_info(tracks)"; var found = false;
        using (var reader = cmd.ExecuteReader()) while (reader.Read()) if (reader.GetString(1) == "edited_fields_json") found = true;
        if (found) return;
        using var tx = c.BeginTransaction(); cmd.Transaction = tx;
        cmd.CommandText = "ALTER TABLE tracks ADD COLUMN edited_fields_json TEXT NOT NULL DEFAULT '[]'"; cmd.ExecuteNonQuery();
        const string fields = "[\"title\",\"artist\",\"album_artist\",\"album\",\"genre\",\"composer\",\"grouping_name\",\"sort_title\",\"sort_artist\",\"sort_album\",\"sort_album_artist\",\"sort_composer\",\"track_number\",\"disc_number\",\"year\",\"rating\",\"location\",\"comments\",\"compilation\",\"enabled\"]";
        cmd.CommandText = "UPDATE tracks SET edited_fields_json=$fields WHERE locally_edited=1"; cmd.Parameters.AddWithValue("$fields", fields); cmd.ExecuteNonQuery(); tx.Commit();
    }
    private static void BackUpBeforeUpgrade(SqliteConnection c, string databasePath, string upgrade)
    {
        var backup = Path.Combine(Path.GetDirectoryName(databasePath)!, $"before-{upgrade}-{DateTime.Now:yyyyMMdd-HHmmss-fffffff}.db");
        using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backup, Pooling = false }.ToString()))
        {
            destination.Open(); c.BackupDatabase(destination);
            // Its indexes use the library's sort order, which the check needs to read them.
            var compareInfo = CultureInfo.InvariantCulture.CompareInfo; destination.CreateCollation("WBTUNES_NOCASE", (left, right) => compareInfo.Compare(left, right, CompareOptions.IgnoreCase));
            using var check = destination.CreateCommand(); check.CommandText = "PRAGMA quick_check";
            if (check.ExecuteScalar() as string != "ok") throw new InvalidDataException($"The library backup {backup} failed its check, so the library was not upgraded.");
        }
    }
    private static void MigrateMediaCategory(SqliteConnection c, string databasePath)
    {
        using var cmd = c.CreateCommand(); cmd.CommandText = "PRAGMA table_info(tracks)"; var found = false;
        using (var reader = cmd.ExecuteReader()) while (reader.Read()) if (reader.GetString(1) == "media_category") found = true;
        if (!found)
        {
            cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM tracks)";
            if ((long)cmd.ExecuteScalar()! != 0)
            {
                // A checked copy of the library before sorting it into sections; the upgrade fails rather than run without one.
                BackUpBeforeUpgrade(c, databasePath, "sections");
            }
            // Add and backfill together so an interrupted upgrade leaves the old schema usable.
            using var tx = c.BeginTransaction(); cmd.Transaction = tx;
            cmd.CommandText = "ALTER TABLE tracks ADD COLUMN media_category TEXT NOT NULL DEFAULT 'music'"; cmd.ExecuteNonQuery();
            ClassifyMediaCategories(c, tx);
            tx.Commit(); cmd.Transaction = null;
        }
        // Music is nearly the whole library, so only the other sections are indexed; music views exclude them by id.
        cmd.CommandText = "CREATE INDEX IF NOT EXISTS tracks_non_music ON tracks(media_category) WHERE media_category<>'music'"; cmd.ExecuteNonQuery();
    }
    /// <summary>
    /// Sets each track's section from its import data: a section exported by another WBTunes library wins; otherwise members of the iTunes Audiobooks list and audiobook files are audiobooks,
    /// and genre "Voice Memo" marks a voice memo. The iTunes Voice Memos list isn't used: an older import can leave a stale copy holding other songs.
    /// A category chosen in Get Info is never changed. Returns the number of tracks whose category changed.
    /// </summary>
    internal static int ClassifyMediaCategories(SqliteConnection c, SqliteTransaction tx)
    {
        using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = """
            WITH books(id) AS (SELECT pi.track_id FROM playlist_items pi JOIN playlists p ON p.id=pi.playlist_id WHERE json_valid(p.raw_metadata) AND json_extract(p.raw_metadata,'$.Audiobooks')=1),
            wanted(id,category) AS (SELECT t.id, CASE
                WHEN json_valid(m.raw_metadata) AND json_extract(m.raw_metadata,'$."WBTunes Section"') IN ('audiobook','voice-memo') THEN json_extract(m.raw_metadata,'$."WBTunes Section"')
                WHEN t.id IN (SELECT id FROM books) OR lower(t.location) LIKE '%.m4b' OR lower(t.location) LIKE '%.aa' OR lower(t.location) LIKE '%.aax'
                  OR t.kind LIKE '%audiobook%' OR t.kind LIKE '%audible%' THEN 'audiobook'
                WHEN t.genre='Voice Memo' COLLATE NOCASE THEN 'voice-memo'
                ELSE 'music' END FROM tracks t LEFT JOIN track_raw_metadata m ON m.track_id=t.id)
            UPDATE tracks SET media_category=w.category FROM wanted w
            WHERE w.id=tracks.id AND tracks.media_category<>w.category
              AND NOT EXISTS(SELECT 1 FROM json_each(CASE WHEN json_valid(tracks.edited_fields_json) THEN tracks.edited_fields_json ELSE '[]' END) WHERE value='media_category')
            """;
        return cmd.ExecuteNonQuery();
    }
    /// <summary>Bit and sample rates were read from each track's raw JSON whenever a track was read, sorted or matched by a smart rule, which made
    /// a bit-rate rule parse every track's JSON. They are now columns, kept by every writer of raw_metadata.</summary>
    private static void MigrateAudioRates(SqliteConnection c)
    {
        using var cmd = c.CreateCommand(); cmd.CommandText = "PRAGMA table_info(tracks)"; var found = false;
        using (var reader = cmd.ExecuteReader()) while (reader.Read()) if (reader.GetString(1) == "bit_rate") found = true;
        if (found) return;
        // Add and backfill together so an interrupted upgrade leaves the old schema usable.
        using var tx = c.BeginTransaction(); cmd.Transaction = tx;
        cmd.CommandText = "ALTER TABLE tracks ADD COLUMN bit_rate INTEGER NOT NULL DEFAULT 0; ALTER TABLE tracks ADD COLUMN sample_rate INTEGER NOT NULL DEFAULT 0;"
            + $"UPDATE tracks SET bit_rate={RawRate("raw_metadata", "Bit Rate")},sample_rate={RawRate("raw_metadata", "Sample Rate")} FROM track_raw_metadata WHERE track_id=tracks.id AND raw_metadata<>'{{}}'";
        cmd.ExecuteNonQuery(); tx.Commit();
        // Filling in every track wrote the whole table to the write-ahead log, which otherwise keeps that size on disk.
        cmd.Transaction = null; cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)"; cmd.ExecuteNonQuery();
    }
    private static void MigrateTrackCounts(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA table_info(tracks)";
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = cmd.ExecuteReader()) while (reader.Read()) columns.Add(reader.GetString(1));
        using var tx = c.BeginTransaction();
        cmd.Transaction = tx;
        if (!columns.Contains("track_count")) { cmd.CommandText = "ALTER TABLE tracks ADD COLUMN track_count INTEGER NOT NULL DEFAULT 0"; cmd.ExecuteNonQuery(); }
        if (!columns.Contains("disc_count")) { cmd.CommandText = "ALTER TABLE tracks ADD COLUMN disc_count INTEGER NOT NULL DEFAULT 0"; cmd.ExecuteNonQuery(); }
        if (!columns.Contains("track_count") || !columns.Contains("disc_count"))
        {
            cmd.CommandText = "UPDATE tracks SET track_count=CASE WHEN json_valid(raw_metadata) THEN coalesce(CAST(json_extract(raw_metadata,'$.\"Track Count\"') AS INTEGER),0) ELSE 0 END,disc_count=CASE WHEN json_valid(raw_metadata) THEN coalesce(CAST(json_extract(raw_metadata,'$.\"Disc Count\"') AS INTEGER),0) ELSE 0 END FROM track_raw_metadata WHERE track_id=tracks.id";
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
    private static void MigrateTrackSorting(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA table_info(tracks)";
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = cmd.ExecuteReader())
            while (reader.Read())
                columns.Add(reader.GetString(1));
        var missing = new[] { ("sort_album_artist", "Sort Album Artist"), ("sort_composer", "Sort Composer") }.Where(x => !columns.Contains(x.Item1)).ToArray();
        if (missing.Length == 0)
            return;
        // Older libraries already retain these original Apple fields in raw_metadata.
        // Add and backfill together so an interrupted upgrade leaves the old schema usable.
        using var tx = c.BeginTransaction();
        cmd.Transaction = tx;
        foreach (var (column, appleKey) in missing)
        {
            cmd.Parameters.Clear();
            cmd.CommandText = $"ALTER TABLE tracks ADD COLUMN {column} TEXT NOT NULL DEFAULT ''";
            cmd.ExecuteNonQuery();
            cmd.CommandText = $"UPDATE tracks SET {column}=coalesce(CAST(json_extract(raw_metadata,$key) AS TEXT),'') FROM track_raw_metadata WHERE track_id=tracks.id AND json_valid(raw_metadata)";
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$key", "$.\"" + appleKey + "\"");
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
    private SqliteConnection Open()
    {
        var c = new SqliteConnection(connectionString);
        c.Open();
        var compareInfo = CultureInfo.InvariantCulture.CompareInfo;
        c.CreateCollation("WBTUNES_NOCASE", (left, right) => compareInfo.Compare(left, right, CompareOptions.IgnoreCase));
        c.CreateFunction<string?, string?, string?, bool>("wbtunes_rule_match", RuleMatches, isDeterministic: true);
        c.CreateFunction<string?, string?, bool>("wbtunes_contains", (value, term) => !string.IsNullOrEmpty(value) && !string.IsNullOrEmpty(term) && compareInfo.IndexOf(value, term, CompareOptions.IgnoreCase) >= 0, isDeterministic: true);
        // A repeatable shuffle, so a seed always gives the same order: a count and its page of results agree, and a playlist's selection lasts.
        c.CreateFunction<long, long, long>("wbtunes_shuffle", (id, seed) =>
        {
            var x = unchecked((ulong)(id ^ seed) + 0x9E3779B97F4A7C15UL);
            x = unchecked((x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL); x = unchecked((x ^ (x >> 27)) * 0x94D049BB133111EBUL);
            return unchecked((long)(x ^ (x >> 31)));
        }, isDeterministic: true);
        using var cmd = c.CreateCommand();
        // A larger page cache, memory-mapped reads and in-memory temp storage speed up the full-library scans behind totals and browser lists.
        // The map covers the whole file up to SQLite's 2 GB limit (a 320,000-song library is about 900 MB); pages past the map are copied
        // through the page cache instead, which made a full scan about three times slower.
        cmd.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=60000; PRAGMA cache_size=-32768; PRAGMA mmap_size=2147418112; PRAGMA temp_store=MEMORY;";
        cmd.ExecuteNonQuery();
        return c;
    }
    /// <summary>How a smart playlist's text rules compare: ignoring case, by the invariant culture.</summary>
    private static bool RuleMatches(string? value, string? term, string? mode)
    {
        value ??= ""; term ??= "";
        var compareInfo = CultureInfo.InvariantCulture.CompareInfo;
        return mode switch
        {
            "contains" => compareInfo.IndexOf(value, term, CompareOptions.IgnoreCase) >= 0,
            "startsWith" => compareInfo.IsPrefix(value, term, CompareOptions.IgnoreCase),
            "endsWith" => compareInfo.IsSuffix(value, term, CompareOptions.IgnoreCase),
            _ => false
        };
    }
    /// <summary>Changes when tracks, playlists or their membership change, but not when only play counts or play dates do.</summary>
    public long GetCatalogVersion()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM catalog_generation WHERE id=1";
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
    // Keep these dependencies aligned with ReadSearchRows and ReadAlbumSummaries.
    // Persistent triggers also see imports and edits made by other processes.
    static void InitializeViewVersions(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS view_versions(id INTEGER PRIMARY KEY CHECK(id=1), search INTEGER NOT NULL, discover INTEGER NOT NULL);
            INSERT OR IGNORE INTO view_versions VALUES(1,0,0);
            CREATE TRIGGER IF NOT EXISTS views_insert AFTER INSERT ON tracks BEGIN
              UPDATE view_versions SET search=search+1, discover=discover+1;
            END;
            CREATE TRIGGER IF NOT EXISTS views_delete AFTER DELETE ON tracks BEGIN
              UPDATE view_versions SET search=search+1, discover=discover+1;
            END;
            """;
        cmd.ExecuteNonQuery();
        const string common = "id,artist,album_artist,album,compilation,imported_plays,local_plays";
        AddTrigger("search", common + ",title,duration_ms");
        AddTrigger("discover", common + ",last_played,local_last_played,date_added,year,media_category,location");

        void AddTrigger(string view, string fields)
        {
            // Metadata writes can include unchanged columns. Compare values before invalidating.
            var changed = string.Join(" OR ", fields.Split(',').Select(field => $"old.{field} IS NOT new.{field}"));
            cmd.CommandText = $"""
                CREATE TRIGGER IF NOT EXISTS views_{view}_update AFTER UPDATE OF {fields} ON tracks
                WHEN {changed} BEGIN UPDATE view_versions SET {view}={view}+1; END;
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public (long Search, long Discover) GetViewVersions()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT search,discover FROM view_versions WHERE id=1";
        using var row = cmd.ExecuteReader();
        if (!row.Read()) throw new InvalidOperationException("Missing library view versions.");
        return (row.GetInt64(0), row.GetInt64(1));
    }

    public string? GetSetting(string key)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key=$k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }
    public void SetSetting(string key, string value)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO settings VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }
    private static string D(DateTime? d) => d?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? "";
    private static DateTime? ParseDate(string text) => DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;
    private static string S(SqliteDataReader r, string name) => r[name] is DBNull ? "" : Convert.ToString(r[name], CultureInfo.InvariantCulture) ?? "";
    private static long N(SqliteDataReader r, string name) => r[name] is DBNull ? 0 : Convert.ToInt64(r[name]);
    private static string CollationFor(string value) => value.All(char.IsAscii) ? "NOCASE" : "WBTUNES_NOCASE";
    // Every track reader selects these columns.
    private const string TrackColumns = "t.id,t.persistent_id,t.title,t.artist,t.album_artist,t.album,t.genre,t.composer,t.grouping_name,t.sort_title,t.sort_artist,t.sort_album,t.sort_album_artist,t.sort_composer,"
        + "t.track_number,t.track_count,t.disc_number,t.disc_count,t.year,t.rating,t.imported_plays,t.local_plays,t.skip_count,t.duration_ms,t.file_size_bytes,t.location,t.source_location,t.kind,t.comments,"
        + "t.date_added,t.last_played,t.local_last_played,t.compilation,t.enabled,t.media_category,max(0,t.bit_rate) AS bit_rate,max(0,t.sample_rate) AS sample_rate";
    private static Track ReadTrack(SqliteDataReader r) => TrackReader(r)(r);
    /// <summary>Resolves column ordinals once per result set; looking them up by name for every field of every row dominated large reads.</summary>
    private static Func<SqliteDataReader, Track> TrackReader(SqliteDataReader schema)
    {
        int id = schema.GetOrdinal("id"), persistentId = schema.GetOrdinal("persistent_id"), title = schema.GetOrdinal("title"), artist = schema.GetOrdinal("artist"),
            albumArtist = schema.GetOrdinal("album_artist"), album = schema.GetOrdinal("album"), genre = schema.GetOrdinal("genre"), composer = schema.GetOrdinal("composer"),
            grouping = schema.GetOrdinal("grouping_name"), sortTitle = schema.GetOrdinal("sort_title"), sortArtist = schema.GetOrdinal("sort_artist"), sortAlbum = schema.GetOrdinal("sort_album"),
            sortAlbumArtist = schema.GetOrdinal("sort_album_artist"), sortComposer = schema.GetOrdinal("sort_composer"), trackNumber = schema.GetOrdinal("track_number"),
            trackCount = schema.GetOrdinal("track_count"), discNumber = schema.GetOrdinal("disc_number"), discCount = schema.GetOrdinal("disc_count"), year = schema.GetOrdinal("year"),
            rating = schema.GetOrdinal("rating"), importedPlays = schema.GetOrdinal("imported_plays"), localPlays = schema.GetOrdinal("local_plays"), skipCount = schema.GetOrdinal("skip_count"),
            duration = schema.GetOrdinal("duration_ms"), fileSize = schema.GetOrdinal("file_size_bytes"), location = schema.GetOrdinal("location"), sourceLocation = schema.GetOrdinal("source_location"),
            kind = schema.GetOrdinal("kind"), bitRate = schema.GetOrdinal("bit_rate"), sampleRate = schema.GetOrdinal("sample_rate"), comments = schema.GetOrdinal("comments"),
            dateAdded = schema.GetOrdinal("date_added"), lastPlayed = schema.GetOrdinal("last_played"), localLastPlayed = schema.GetOrdinal("local_last_played"),
            compilation = schema.GetOrdinal("compilation"), enabled = schema.GetOrdinal("enabled"), mediaCategory = schema.GetOrdinal("media_category");
        return r =>
        {
            string Text(int i) => r.IsDBNull(i) ? "" : r.GetString(i);
            long Number(int i) => r.IsDBNull(i) ? 0 : r.GetInt64(i);
            var imported = Text(lastPlayed); var local = Text(localLastPlayed);
            return new Track
            {
                Id = Number(id), PersistentId = Text(persistentId), Title = Text(title), Artist = Text(artist), AlbumArtist = Text(albumArtist), Album = Text(album),
                Genre = Text(genre), Composer = Text(composer), Grouping = Text(grouping), SortTitle = Text(sortTitle), SortArtist = Text(sortArtist), SortAlbum = Text(sortAlbum),
                SortAlbumArtist = Text(sortAlbumArtist), SortComposer = Text(sortComposer), TrackNumber = (int)Number(trackNumber), TrackCount = (int)Number(trackCount),
                DiscNumber = (int)Number(discNumber), DiscCount = (int)Number(discCount), Year = (int)Number(year), Rating = (int)Number(rating),
                PlayCount = Number(importedPlays) + Number(localPlays), SkipCount = Number(skipCount), DurationMs = Number(duration), FileSizeBytes = Number(fileSize),
                Location = Text(location), SourceLocation = Text(sourceLocation), Kind = Text(kind), BitRateKbps = (int)Number(bitRate), SampleRate = (int)Number(sampleRate),
                Comments = Text(comments), DateAdded = ParseDate(Text(dateAdded)), LastPlayed = ParseDate(string.CompareOrdinal(imported, local) >= 0 ? imported : local),
                Compilation = Number(compilation) != 0, Enabled = Number(enabled) != 0, MediaCategory = Text(mediaCategory)
            };
        };
    }
    private static string Filter(TrackQuery q, SqliteCommand cmd, string prefix = "", HashSet<string>? referencePath = null)
    {
        referencePath ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clauses = new List<string> { "1=1" };
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            {
                var searchColumns = q.SearchField switch
                {
                    "Title" => new[] { "t.title" }, "Artist" => new[] { "t.artist" }, "Album artist" => new[] { "t.album_artist" },
                    "Album" => new[] { "t.album" }, "Genre" => new[] { "t.genre" }, "Composer" => new[] { "t.composer" },
                    "Grouping" => new[] { "t.grouping_name" }, "Comments" => new[] { "t.comments" }, "Location" => new[] { "t.location" },
                    "Year" => new[] { "CAST(t.year AS TEXT)" }, "Rating" => new[] { "CAST(t.rating AS TEXT)" }, "Play count" => new[] { "CAST(t.imported_plays+t.local_plays AS TEXT)" }, "Skip count" => new[] { "CAST(t.skip_count AS TEXT)" }, "Compilation" => new[] { "CASE WHEN t.compilation!=0 THEN 'true' ELSE 'false' END" }, "Enabled" => new[] { "CASE WHEN t.enabled!=0 THEN 'true' ELSE 'false' END" }, "Kind" => new[] { "t.kind" },
                    "Track number" => new[] { "CAST(t.track_number AS TEXT)" }, "Disc number" => new[] { "CAST(t.disc_number AS TEXT)" }, "Date added" => new[] { "t.date_added" },
                    "Last played" => new[] { "max(coalesce(t.last_played,''),coalesce(t.local_last_played,''))" }, "Size" => new[] { "CAST(t.file_size_bytes AS TEXT)" },
                    _ => new[]
                    {
                        "t.title", "t.artist", "t.album_artist", "t.album", "t.genre", "t.composer", "t.grouping_name", "t.comments",
                        "t.location", "t.kind", "t.sort_title", "t.sort_artist", "t.sort_album_artist", "t.sort_album", "t.sort_composer",
                        "CAST(t.year AS TEXT)", "CAST(t.rating AS TEXT)", "CAST(t.imported_plays+t.local_plays AS TEXT)", "CAST(t.skip_count AS TEXT)",
                        "CAST(t.track_number AS TEXT)", "CAST(t.disc_number AS TEXT)", "CAST(t.file_size_bytes AS TEXT)",
                        "t.date_added", "max(coalesce(t.last_played,''),coalesce(t.local_last_played,''))",
                        "CASE WHEN t.compilation!=0 THEN 'true' ELSE 'false' END", "CASE WHEN t.enabled!=0 THEN 'true' ELSE 'false' END"
                    }
                };
                // Each word must match, but may match a different field in the all-fields view.
                var words = q.Search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                for (var wordIndex = 0; wordIndex < words.Length; wordIndex++)
                {
                    var word = words[wordIndex];
                    var parameter = $"{prefix}search{wordIndex}";
                    var allTextEligible = searchColumns.Length > 1 && word.Any(char.IsAsciiLetter)
                        && !"true".Contains(word, StringComparison.OrdinalIgnoreCase) && !"false".Contains(word, StringComparison.OrdinalIgnoreCase);
                    if ((searchColumns.Length == 1 && searchColumns[0].StartsWith("t.") || allTextEligible) && word.Length >= 3 && word.All(char.IsAscii)
                        && word.All(char.IsAsciiLetterOrDigit))
                    {
                        var indexed = new[] { "title", "artist", "album_artist", "album", "genre", "composer", "grouping_name", "comments", "location", "kind" };
                        var column = searchColumns[0][2..];
                        if (allTextEligible || indexed.Contains(column))
                        {
                            clauses.Add($"t.id IN (SELECT rowid FROM tracks_search WHERE tracks_search MATCH ${parameter}fts)");
                            cmd.Parameters.AddWithValue("$" + parameter + "fts", (allTextEligible ? "" : column + " : ") + "\"" + word + "\"");
                        }
                    }
                    var unicodeSearch = word.Any(character => !char.IsAscii(character));
                    // Every field in one call into .NET rather than one call each: a word holds no whitespace, so it can't match across the spaces
                    // joining the fields. Calling for each of the 26 fields took 6.5 s on a 300,000-song library, against about 2.5 s.
                    if (unicodeSearch && searchColumns.Length > 1) clauses.Add($"wbtunes_contains({string.Join("||' '||", searchColumns.Select(col => $"coalesce({col},'')"))},${parameter})");
                    else clauses.Add("(" + string.Join(" OR ", searchColumns.Select(col => unicodeSearch ? $"wbtunes_contains({col},${parameter})" : $"{col} LIKE ${parameter} ESCAPE '\\'")) + ")");
                    var searchValue = unicodeSearch ? word : "%" + word.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                    cmd.Parameters.AddWithValue("$" + parameter, searchValue);
                }
            }
        }

        foreach (var (name, value) in new[] { ("artist", q.Artist), ("album_artist", q.AlbumArtist), ("album", q.Album), ("genre", q.Genre), ("composer", q.Composer), ("grouping_name", q.Grouping) })
            if (value != null)
            {
                var expression = name == "album_artist" ? "coalesce(nullif(trim(t.album_artist),''),t.artist)" : $"t.{name}";
                clauses.Add($"{expression}=${prefix}{name} COLLATE {CollationFor(value)}");
                cmd.Parameters.AddWithValue("$" + prefix + name, value);
            }
        foreach (var (name, value) in new[] { ("title", q.RuleTitle), ("artist", q.RuleArtist), ("album_artist", q.RuleAlbumArtist), ("album", q.RuleAlbum), ("genre", q.RuleGenre), ("composer", q.RuleComposer), ("grouping_name", q.RuleGrouping) })
            if (!string.IsNullOrWhiteSpace(value))
            {
                clauses.Add($"t.{name}=${prefix}rule_{name} COLLATE {CollationFor(value)}");
                cmd.Parameters.AddWithValue($"${prefix}rule_{name}", value.Trim());
            }
        foreach (var (name, values) in new[] { ("album", q.Albums), ("genre", q.Genres), ("composer", q.Composers), ("grouping_name", q.Groupings) })
            if (values.Count > 0)
            {
                var terms = new List<string>();
                var collation = values.Any(value => !value.All(char.IsAscii)) ? "WBTUNES_NOCASE" : "NOCASE";
                for (var i = 0; i < values.Count; i++) { var parameter = $"${prefix}{name}_{i}"; terms.Add($"t.{name}={parameter} COLLATE {collation}"); cmd.Parameters.AddWithValue(parameter, values[i]); }
                clauses.Add("(" + string.Join(" OR ", terms) + ")");
            }
        AddArtistChoices(q.Artists, "t.artist", "artist", q.CompilationArtistGroup && !q.CompilationArtistGroupOnAlbumArtist, cmd, clauses, prefix);
        AddArtistChoices(q.AlbumArtists, "coalesce(nullif(trim(t.album_artist),''),t.artist)", "album_artist", q.CompilationArtistGroup && q.CompilationArtistGroupOnAlbumArtist, cmd, clauses, prefix);
        AddNumericChoices(q.Years, "t.year", "year", cmd, clauses, prefix);
        AddNumericChoices(q.TrackNumbers, "t.track_number", "track_number", cmd, clauses, prefix);
        AddNumericChoices(q.DiscNumbers, "t.disc_number", "disc_number", cmd, clauses, prefix);
        AddNumericChoices(q.Ratings, "t.rating", "rating", cmd, clauses, prefix);
        AddNumericChoices(q.PlayCounts, "t.imported_plays+t.local_plays", "plays", cmd, clauses, prefix);
        AddNumericChoices(q.SkipCounts, "t.skip_count", "skips", cmd, clauses, prefix);
        AddNumericChoices(q.CompilationStates, "t.compilation", "compilation", cmd, clauses, prefix);
        AddNumericChoices(q.EnabledStates, "t.enabled", "enabled", cmd, clauses, prefix);
        AddStringChoices(q.DateAddedDays.Select(day => day == "Unknown" ? "" : day).ToArray(), "substr(coalesce(t.date_added,''),1,10)", "date_added_day", cmd, clauses, prefix);
        AddStringChoices(q.LastPlayedDays.Select(day => day == "Never" ? "" : day).ToArray(), "substr(max(coalesce(t.last_played,''),coalesce(t.local_last_played,'')),1,10)", "last_played_day", cmd, clauses, prefix);
        if (q.Kinds.Count > 0)
        {
            var terms = new List<string>();
            var collation = q.Kinds.Any(value => !value.All(char.IsAscii)) ? "WBTUNES_NOCASE" : "NOCASE";
            for (var i = 0; i < q.Kinds.Count; i++) { var parameter = $"${prefix}kind_{i}"; terms.Add($"t.kind={parameter} COLLATE {collation}"); cmd.Parameters.AddWithValue(parameter, q.Kinds[i]); }
            clauses.Add("(" + string.Join(" OR ", terms) + ")");
        }
        if (q.MediaCategory != null)
        {
            if (!MediaCategories.IsValid(q.MediaCategory)) throw new ArgumentException("Unknown media category.");
            // Both forms repeat the partial index's condition literally; SQLite won't infer it from an equality. Music excludes the few other tracks by id, so the sort and facet indexes still cover music views.
            clauses.Add(q.MediaCategory == MediaCategories.Music ? MusicOnly : $"t.id IN (SELECT id FROM tracks WHERE media_category<>'music' AND media_category='{q.MediaCategory}')");
        }
        if (q.PlaylistId.HasValue)
        {
            clauses.Add($"pi.playlist_id=${prefix}playlist");
            cmd.Parameters.AddWithValue("$" + prefix + "playlist", q.PlaylistId.Value);
        }
        if (q.MinimumRating.HasValue)
        {
            clauses.Add($"t.rating >= ${prefix}rating");
            cmd.Parameters.AddWithValue("$" + prefix + "rating", q.MinimumRating.Value);
        }
        if (q.MaximumRating.HasValue) { clauses.Add($"t.rating <= ${prefix}max_rating"); cmd.Parameters.AddWithValue("$" + prefix + "max_rating", q.MaximumRating.Value); }
        if (q.MinimumYear.HasValue) { clauses.Add($"t.year >= ${prefix}min_year"); cmd.Parameters.AddWithValue("$" + prefix + "min_year", q.MinimumYear.Value); }
        if (q.MaximumYear.HasValue) { clauses.Add($"t.year <= ${prefix}max_year"); cmd.Parameters.AddWithValue("$" + prefix + "max_year", q.MaximumYear.Value); }
        if (q.MinimumPlayCount.HasValue) { clauses.Add($"t.imported_plays+t.local_plays >= ${prefix}min_plays"); cmd.Parameters.AddWithValue("$" + prefix + "min_plays", q.MinimumPlayCount.Value); }
        if (q.MaximumPlayCount.HasValue)
        {
            clauses.Add($"t.imported_plays+t.local_plays <= ${prefix}plays");
            cmd.Parameters.AddWithValue("$" + prefix + "plays", q.MaximumPlayCount.Value);
        }
        if (q.MinimumDurationMs.HasValue) { clauses.Add($"t.duration_ms >= ${prefix}min_duration"); cmd.Parameters.AddWithValue("$" + prefix + "min_duration", q.MinimumDurationMs.Value); }
        if (q.MaximumDurationMs.HasValue) { clauses.Add($"t.duration_ms <= ${prefix}max_duration"); cmd.Parameters.AddWithValue("$" + prefix + "max_duration", q.MaximumDurationMs.Value); }
        if (q.MinimumFileSizeBytes.HasValue) { clauses.Add($"t.file_size_bytes >= ${prefix}min_size"); cmd.Parameters.AddWithValue("$" + prefix + "min_size", q.MinimumFileSizeBytes.Value); }
        if (q.MaximumFileSizeBytes.HasValue) { clauses.Add($"t.file_size_bytes <= ${prefix}max_size"); cmd.Parameters.AddWithValue("$" + prefix + "max_size", q.MaximumFileSizeBytes.Value); }
        if (q.RuleGroup != null)
        {
            var index = 0;
            clauses.Add(CompileSmartGroup(q.RuleGroup, cmd, prefix + "group_", ref index, 0, referencePath));
        }
        if (q.RequiredRule != null)
            clauses.Add("(" + Filter(q.RequiredRule, cmd, prefix + "smart_", referencePath) + ")");
        var where = string.Join(" AND ", clauses);
        if (q.SelectionLimit is { } limit)
        {
            // Like iTunes, take matching tracks in the chosen order until the next one would pass the limit.
            if (q.PlaylistId.HasValue || limit.Value <= 0) throw new InvalidDataException("Unsupported smart playlist limit.");
            var selectionJoin = "";
            var selectionOrder = SelectionOrder(limit, cmd, prefix, ref selectionJoin);
            var (measure, scale) = limit.Unit switch
            {
                "items" => ("1", 1L), "minutes" => ("t.duration_ms", 60_000L), "hours" => ("t.duration_ms", 3_600_000L),
                "MB" => ("t.file_size_bytes", 1L << 20), "GB" => ("t.file_size_bytes", 1L << 30),
                _ => throw new InvalidDataException("Unsupported smart playlist limit unit.")
            };
            var parameter = $"${prefix}limit";
            cmd.Parameters.AddWithValue(parameter, checked(limit.Value * scale));
            where = $"t.id IN (SELECT id FROM (SELECT t.id AS id, sum({measure}) OVER (ORDER BY {selectionOrder}, t.id ROWS UNBOUNDED PRECEDING) AS running FROM tracks t {selectionJoin} WHERE {where}) WHERE running <= {parameter})";
        }
        return where;
    }
    private const string MusicOnly = "t.id NOT IN (SELECT id FROM tracks WHERE media_category<>'music')";
    /// <summary>The index that already holds the whole library in the order of its first sort column, when nothing but the section filters the list.
    /// SQLite's planner otherwise reads and sorts every track to show the first page (about 100 ms for 300,000 songs, against 1 ms),
    /// because the index covers only the first part of the order. Filtered lists are left to the planner, which may have a better way in.</summary>
    private static string SortIndexHint(TrackQuery q, string where)
    {
        if (q.PlaylistId.HasValue || q.SmartOrderJoined || where is not ("1=1" or "1=1 AND " + MusicOnly)) return "";
        var first = q.Sorts is { Count: > 0 } ? q.Sorts[0].Field : q.SortBy;
        // Only columns whose values rarely repeat: songs sharing a value are still sorted among themselves, and the many sharing a rating,
        // a year or a play count of zero made that slower than the planner's own way.
        return first switch { "DateAdded" => "INDEXED BY tracks_date_added", "DurationMs" => "INDEXED BY tracks_duration", "FileSizeBytes" => "INDEXED BY tracks_file_size", _ => "" };
    }
    private const string AlbumOrder = "coalesce(nullif(t.sort_album,''),t.album) COLLATE NOCASE,t.disc_number,t.track_number";
    private const string ArtistOrder = "coalesce(nullif(t.sort_artist,''),t.artist) COLLATE NOCASE," + AlbumOrder;
    private static string SelectionOrder(SmartLimit limit, SqliteCommand cmd, string prefix, ref string join)
    {
        const string lastPlayed = "julianday(nullif(max(coalesce(t.last_played,''),coalesce(t.local_last_played,'')),''))", added = "julianday(nullif(t.date_added,''))";
        return limit.Selection switch
        {
            "random" => RandomSelectionOrder(limit, cmd, prefix, ref join), "album" => AlbumOrder, "artist" => ArtistOrder,
            "genre" => "t.genre COLLATE NOCASE," + AlbumOrder, "name" => "coalesce(nullif(t.sort_title,''),t.title) COLLATE NOCASE",
            "highestRated" => "t.rating DESC", "lowestRated" => "t.rating",
            "mostRecentlyPlayed" => lastPlayed + " DESC", "leastRecentlyPlayed" => lastPlayed,
            "mostOftenPlayed" => "(t.imported_plays+t.local_plays) DESC", "leastOftenPlayed" => "(t.imported_plays+t.local_plays)",
            "mostRecentlyAdded" => added + " DESC", "leastRecentlyAdded" => added,
            _ => throw new InvalidDataException("Unsupported smart playlist limit selection.")
        };
    }
    /// <summary>Numbers a live smart playlist's tracks in the order its rules generate: the limit's selection order, otherwise by artist and album. Browser filters don't renumber them.</summary>
    private static (string Order, string From) SmartOrderSource(TrackQuery q, SqliteCommand cmd)
    {
        if (q.SmartPlaylistId == null || q.RequiredRule is not { } rule) return ("NULL", "");
        var join = ""; var order = rule.SelectionLimit is { } limit ? SelectionOrder(limit, cmd, "so_", ref join) : ArtistOrder;
        var where = Filter(rule, cmd, "so_rule_");
        q.SmartOrderJoined = true;
        return ("so.ord", $"JOIN (SELECT t.id AS id,row_number() OVER (ORDER BY {order},t.id)-1 AS ord FROM tracks t {join} WHERE {where}) so ON so.id=t.id");
    }
    /// <summary>Saved picks come first, so they stay until they stop matching; the playlist's seed then decides which songs fill any room.</summary>
    private static string RandomSelectionOrder(SmartLimit limit, SqliteCommand cmd, string prefix, ref string join)
    {
        var seedParameter = $"${prefix}limit_seed";
        if (limit.OwnerPlaylistId is not { } owner) { cmd.Parameters.AddWithValue(seedParameter, 0L); return $"wbtunes_shuffle(t.id,{seedParameter})"; }
        using var lookup = cmd.Connection!.CreateCommand(); lookup.Transaction = cmd.Transaction;
        lookup.CommandText = "SELECT seed FROM smart_limit_seeds WHERE playlist_id=$id"; lookup.Parameters.AddWithValue("$id", owner);
        cmd.Parameters.AddWithValue(seedParameter, lookup.ExecuteScalar() is long seed ? seed : owner);
        var ownerParameter = $"${prefix}limit_owner"; cmd.Parameters.AddWithValue(ownerParameter, owner);
        join = $"LEFT JOIN smart_limit_picks lp ON lp.playlist_id={ownerParameter} AND lp.track_id=t.id";
        return $"lp.position IS NULL,lp.position,wbtunes_shuffle(t.id,{seedParameter})";
    }
    private static string CompileSmartGroup(SmartRuleGroup group, SqliteCommand cmd, string prefix, ref int index, int depth, HashSet<string> referencePath)
    {
        if (depth > 16 || group.Rules.Count + group.Groups.Count > 100)
            throw new InvalidDataException("Smart playlist rules exceed the supported complexity.");
        var match = group.Match.ToLowerInvariant();
        if (match is not ("all" or "any")) throw new InvalidDataException("Unknown smart playlist group operator.");
        var terms = new List<string>();
        foreach (var rule in group.Rules)
        {
            if (rule.Field == "Section")
            {
                if (rule.Operator is not ("is" or "isNot") || !MediaCategories.IsValid(rule.Value)) throw new InvalidDataException("Invalid section rule.");
                terms.Add($"t.media_category{(rule.Operator == "is" ? "=" : "<>")}'{rule.Value}'");
                continue;
            }
            if (rule.Field == "MediaKind")
            {
                if (rule.Operator is not ("is" or "isNot") || rule.Value is not ("Music" or "Audiobooks" or "ExcludedVideo" or "ExcludedPodcast") || string.IsNullOrWhiteSpace(rule.SourceLibraryId)) throw new InvalidDataException("Invalid media-kind rule.");
                if (rule.Value is "ExcludedVideo" or "ExcludedPodcast") { terms.Add(rule.Operator == "is" ? "1=0" : "1=1"); continue; }
                var lib = "$" + prefix + index++; cmd.Parameters.AddWithValue(lib, rule.SourceLibraryId);
                string Membership(string field) => $"EXISTS (SELECT 1 FROM playlists mp JOIN playlist_items mi ON mi.playlist_id=mp.id WHERE mp.library_id={lib} AND json_valid(mp.raw_metadata) AND json_extract(mp.raw_metadata,'$.{field}')=1 AND mi.track_id=t.id)";
                var music = Membership("Music"); var books = Membership("Audiobooks");
                // Newly added local audio is music unless a source category explicitly identifies it as an audiobook.
                var isMusic = $"({music} OR (t.library_id='local' AND NOT {books}))";
                var known = $"({isMusic} OR {books})";
                var matches = rule.Value == "Music" ? isMusic : books;
                terms.Add(rule.Operator == "isNot" ? $"({known} AND NOT ({matches}))" : matches); continue;
            }
            if (rule.Field == "Location")
            {
                if (rule.Operator is not ("is" or "isNot") || rule.Value != "Computer") throw new InvalidDataException("Invalid location rule.");
                // iTunes treats purchases it has no file for as Remote; everything else, including new local audio, is on this computer.
                const string onComputer = "(t.location<>'' OR t.is_remote=0)";
                terms.Add(rule.Operator == "is" ? onComputer : "NOT " + onComputer); continue;
            }
            if (rule.Field == "Playlist")
            {
                if (rule.Operator is not ("is" or "isNot") || string.IsNullOrWhiteSpace(rule.SourceLibraryId) || string.IsNullOrWhiteSpace(rule.Value))
                    throw new InvalidDataException("Invalid playlist membership rule.");
                var libraryParameter = "$" + prefix + index++; var playlistParameter = "$" + prefix + index++;
                cmd.Parameters.AddWithValue(libraryParameter, rule.SourceLibraryId); cmd.Parameters.AddWithValue(playlistParameter, rule.Value);
                using var lookup = cmd.Connection!.CreateCommand();
                lookup.Transaction = cmd.Transaction;
                lookup.CommandText = "SELECT is_folder,is_smart,smart_rules_json,id FROM playlists WHERE library_id=$lib AND persistent_id=$id";
                lookup.Parameters.AddWithValue("$lib", rule.SourceLibraryId); lookup.Parameters.AddWithValue("$id", rule.Value);
                using var reader = lookup.ExecuteReader();
                if (!reader.Read() || reader.GetInt64(0) != 0) { terms.Add("1=0"); continue; }
                var isSmart = reader.GetInt64(1) != 0; var smartJson = reader.GetString(2); var referencedId = reader.GetInt64(3); reader.Close();
                string matches;
                if (isSmart)
                {
                    if (string.IsNullOrWhiteSpace(smartJson)) { terms.Add("1=0"); continue; }
                    var key = rule.SourceLibraryId + "\0" + rule.Value;
                    if (!referencePath.Add(key)) { terms.Add("1=0"); continue; }
                    try
                    {
                        var referenced = JsonSerializer.Deserialize<TrackQuery>(smartJson) ?? throw new InvalidDataException("Invalid referenced smart playlist.");
                        referenced.PlaylistId = null;
                        if (referenced.SelectionLimit != null) referenced.SelectionLimit.OwnerPlaylistId = referencedId;
                        matches = "(" + Filter(referenced, cmd, prefix + "ref_" + index++ + "_", referencePath) + ")";
                    }
                    finally { referencePath.Remove(key); }
                }
                else matches = $"EXISTS (SELECT 1 FROM playlists sp JOIN playlist_items si ON si.playlist_id=sp.id WHERE sp.library_id={libraryParameter} AND sp.persistent_id={playlistParameter} AND si.track_id=t.id)";
                terms.Add(rule.Operator == "isNot" ? "NOT (" + matches + ")" : matches); continue;
            }
            if (rule.Field is "DateAdded" or "LastPlayed")
            {
                var dateColumn = rule.Field == "DateAdded" ? "t.date_added" : "max(coalesce(t.last_played,''),coalesce(t.local_last_played,''))";
                var dateParameter = "$" + prefix + index++;
                if (rule.Operator is "isAfter" or "isBefore")
                {
                    if (!DateTimeOffset.TryParse(rule.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)) throw new InvalidDataException("A date rule needs a valid date.");
                    cmd.Parameters.AddWithValue(dateParameter, date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                    terms.Add($"({dateColumn}<>'' AND julianday({dateColumn}) {(rule.Operator == "isAfter" ? ">" : "<")} julianday({dateParameter}))");
                }
                else if (rule.Operator is "withinLast" or "notWithinLast")
                {
                    if (!long.TryParse(rule.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) || seconds < 0) throw new InvalidDataException("A relative date rule needs a nonnegative number of seconds.");
                    cmd.Parameters.AddWithValue(dateParameter, seconds);
                    terms.Add($"({dateColumn}<>'' AND (julianday('now') - julianday({dateColumn})) * 86400 {(rule.Operator == "withinLast" ? "<" : ">=")} {dateParameter})");
                }
                else throw new InvalidDataException("Unsupported date rule operator.");
                continue;
            }
            var (column, numeric) = rule.Field switch
            {
                "Title" => ("t.title", false), "Artist" => ("t.artist", false), "AlbumArtist" => ("t.album_artist", false),
                "Album" => ("t.album", false), "Genre" => ("t.genre", false), "Composer" => ("t.composer", false),
                "Grouping" => ("t.grouping_name", false), "Comments" => ("t.comments", false), "Kind" => ("t.kind", false),
                "Year" => ("t.year", true), "Rating" => ("t.rating", true), "PlayCount" => ("(t.imported_plays+t.local_plays)", true),
                "SkipCount" => ("t.skip_count", true), "DurationMs" => ("t.duration_ms", true), "FileSizeBytes" => ("t.file_size_bytes", true),
                "TrackNumber" => ("t.track_number", true), "DiscNumber" => ("t.disc_number", true), "Compilation" => ("t.compilation", true),
                "BitRate" => ("t.bit_rate", true), "SampleRate" => ("t.sample_rate", true),
                "BPM" => ("t.bpm", true),
                _ => throw new InvalidDataException($"Unsupported smart playlist field: {rule.Field}")
            };
            var parameter = "$" + prefix + index++;
            if (numeric)
            {
                if (!long.TryParse(rule.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    throw new InvalidDataException("A numeric smart playlist rule needs an integer value.");
                var op = rule.Operator switch { "is" => "=", "isNot" => "<>", "greaterThan" => ">", "lessThan" => "<", "atLeast" => ">=", "atMost" => "<=", _ => throw new InvalidDataException("Unsupported numeric smart playlist operator.") };
                cmd.Parameters.AddWithValue(parameter, value);
                terms.Add($"{column} {op} {parameter}");
            }
            else
            {
                if (rule.Operator is "is" or "isNot")
                {
                    cmd.Parameters.AddWithValue(parameter, rule.Value);
                    terms.Add($"{column} {(rule.Operator == "is" ? "=" : "<>")} {parameter} COLLATE WBTUNES_NOCASE");
                }
                else
                {
                    var mode = rule.Operator switch { "contains" or "doesNotContain" => "contains", "startsWith" => "startsWith", "endsWith" => "endsWith", _ => throw new InvalidDataException("Unsupported text smart playlist operator.") };
                    cmd.Parameters.AddWithValue(parameter, rule.Value);
                    var expression = $"wbtunes_rule_match({column},{parameter},'{mode}')";
                    // Most songs leave fields such as Comments and Grouping empty. When the term can't match an empty field, SQLite skips those songs without calling into .NET.
                    if (!RuleMatches("", rule.Value, mode)) expression = $"({column}<>'' AND {expression})";
                    terms.Add(rule.Operator == "doesNotContain" ? "NOT (" + expression + ")" : expression);
                }
            }
        }
        foreach (var child in group.Groups) terms.Add(CompileSmartGroup(child, cmd, prefix, ref index, depth + 1, referencePath));
        return terms.Count == 0 ? (match == "all" ? "1=1" : "1=0") : "(" + string.Join(match == "all" ? " AND " : " OR ", terms) + ")";
    }
    private static void AddNumericChoices<T>(IReadOnlyList<T> values, string expression, string parameterName, SqliteCommand cmd, List<string> clauses, string prefix) where T : struct
    {
        if (values.Count == 0) return;
        var terms = new List<string>();
        for (var i = 0; i < values.Count; i++) { var parameter = $"${prefix}{parameterName}_{i}"; terms.Add($"({expression})={parameter}"); cmd.Parameters.AddWithValue(parameter, values[i]); }
        clauses.Add("(" + string.Join(" OR ", terms) + ")");
    }
    private static void AddStringChoices(IReadOnlyList<string> values, string expression, string parameterName, SqliteCommand cmd, List<string> clauses, string prefix)
    {
        if (values.Count == 0) return;
        var terms = new List<string>();
        for (var i = 0; i < values.Count; i++) { var parameter = $"${prefix}{parameterName}_{i}"; terms.Add($"{expression}={parameter}"); cmd.Parameters.AddWithValue(parameter, values[i]); }
        clauses.Add("(" + string.Join(" OR ", terms) + ")");
    }
    private static void AddArtistChoices(IReadOnlyList<string> values, string expression, string parameterName, bool includeCompilations, SqliteCommand cmd, List<string> clauses, string prefix)
    {
        if (values.Count == 0 && !includeCompilations) return;
        var terms = new List<string>();
        var collation = values.Any(value => !value.All(char.IsAscii)) ? "WBTUNES_NOCASE" : "NOCASE";
        for (var i = 0; i < values.Count; i++) { var parameter = $"${prefix}{parameterName}_{i}"; terms.Add($"{expression}={parameter} COLLATE {collation}"); cmd.Parameters.AddWithValue(parameter, values[i]); }
        if (includeCompilations) terms.Add("t.compilation!=0");
        clauses.Add("(" + string.Join(" OR ", terms) + ")");
    }
    private const string Join = " JOIN playlist_items pi ON pi.track_id=t.id ";
    private TrackQuery ExpandSmart(TrackQuery source, SqliteConnection c)
    {
        if (!source.PlaylistId.HasValue)
            return source;
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT smart_rules_json FROM playlists WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", source.PlaylistId.Value);
        if (cmd.ExecuteScalar() is not string json || string.IsNullOrEmpty(json))
            return source;
        var rule = JsonSerializer.Deserialize<TrackQuery>(json) ?? new();
        rule.PlaylistId = null;
        if (rule.SelectionLimit != null) rule.SelectionLimit.OwnerPlaylistId = source.PlaylistId;
        var query = JsonSerializer.Deserialize<TrackQuery>(JsonSerializer.Serialize(source))!;
        query.PlaylistId = null;
        query.RequiredRule = rule;
        query.SmartPlaylistId = source.PlaylistId;
        return query;
    }
    // Who an album belongs to when sorting: its album artist, else its artist. A compilation's songs stay together whoever sings them.
    private const string AlbumOwnerSortIndexed = "CASE WHEN compilation!=0 THEN '' ELSE coalesce(nullif(trim(album_artist),''),artist) END";
    private const string AlbumOwnerSort = "CASE WHEN t.compilation!=0 THEN '' ELSE coalesce(nullif(trim(t.album_artist),''),t.artist) END";
    // The album an album heading in the song list stands for: the same owner and compilation grouping the Albums view uses.
    private static string AlbumOwner(bool groupCompilations) => groupCompilations ? "CASE WHEN t.compilation!=0 THEN 'Compilations' ELSE coalesce(nullif(trim(t.album_artist),''),t.artist) END" : "coalesce(nullif(trim(t.album_artist),''),t.artist)";
    private static string AlbumCompilation(bool groupCompilations) => groupCompilations ? "CASE WHEN t.compilation!=0 THEN 1 ELSE 0 END" : "0";
    private static readonly HashSet<string> NonTextSorts = new(StringComparer.OrdinalIgnoreCase)
        { "Id", "SkipCount", "Compilation", "Enabled", "TrackNumber", "DiscNumber", "Year", "Rating", "PlayCount", "DurationMs", "FileSizeBytes", "BitRate", "SampleRate", "DateAdded", "LastPlayed" };
    private static string SortExpression(TrackQuery q)
    {
        var terms = q.Sorts is { Count: > 0 } ? q.Sorts : new List<SortTerm> { new(q.SortBy, q.Desc) };
        var expressions = new List<string>();
        var albumTerm = terms.FirstOrDefault(term => term.Field.Equals("Album", StringComparison.OrdinalIgnoreCase));
        var albumArtistTerm = terms.FirstOrDefault(term => term.Field.Equals("AlbumArtist", StringComparison.OrdinalIgnoreCase));
        foreach (var term in terms)
        {
            var sort = Fields.TryGetValue(term.Field, out var field) ? field : "title";
            if (q.Sorts is { Count: > 0 } && !Fields.ContainsKey(term.Field) && !term.Field.Equals("PlaylistOrder", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Unsupported sort field: {term.Field}", nameof(q));
            if (term.Field.Equals("Title", StringComparison.OrdinalIgnoreCase))
                sort = "coalesce(nullif(t.sort_title,''),t.title)";
            if (term.Field.Equals("Artist", StringComparison.OrdinalIgnoreCase))
                sort = "coalesce(nullif(t.sort_artist,''),t.artist)";
            if (term.Field.Equals("AlbumArtist", StringComparison.OrdinalIgnoreCase))
                sort = "coalesce(nullif(t.sort_album_artist,''),t.album_artist)";
            if (term.Field.Equals("Album", StringComparison.OrdinalIgnoreCase))
                sort = "coalesce(nullif(t.sort_album,''),t.album)";
            if (term.Field.Equals("Composer", StringComparison.OrdinalIgnoreCase))
                sort = "coalesce(nullif(t.sort_composer,''),t.composer)";
            if (term.Field.Equals("PlaylistOrder", StringComparison.OrdinalIgnoreCase) && q.PlaylistId.HasValue)
                sort = "pi.position";
            if (term.Field.Equals("PlaylistOrder", StringComparison.OrdinalIgnoreCase) && q.SmartOrderJoined)
                sort = "so.ord";
            // Numbers and stored dates (all one UTC format) sort the same without the text collation, which kept SQLite off their indexes
            // and called into .NET for every date compared.
            var plain = sort is "pi.position" or "so.ord" || NonTextSorts.Contains(term.Field) && Fields.ContainsKey(term.Field);
            expressions.Add($"{sort}{(plain ? "" : " COLLATE WBTUNES_NOCASE")} {(term.Desc ? "DESC" : "ASC")}");
        }
        // By album name alone, two albums called "Greatest Hits" would interleave track by track; by album artist alone, every album
        // of one artist would. Each album stays together, in disc and track order.
        if (albumArtistTerm != null && albumTerm == null) expressions.Add($"coalesce(nullif(t.sort_album,''),t.album) COLLATE WBTUNES_NOCASE {(albumArtistTerm.Desc ? "DESC" : "ASC")}");
        if ((albumTerm ?? albumArtistTerm) is { } owned) expressions.Add($"{AlbumOwnerSort} COLLATE WBTUNES_NOCASE {(owned.Desc ? "DESC" : "ASC")}");
        expressions.Add("t.disc_number,t.track_number,t.id");
        if (q.PlaylistId.HasValue)
            expressions.Add("pi.position");
        return string.Join(",", expressions);
    }
    public IReadOnlyList<Track> QueryTracks(TrackQuery query, CancellationToken cancellationToken = default)
    {
        using var c = Open();
        cancellationToken.ThrowIfCancellationRequested(); using var cancellation = cancellationToken.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
        var q = ExpandSmart(query, c);
        using var cmd = c.CreateCommand();
        var where = Filter(q, cmd); var smartOrder = SmartOrderSource(q, cmd);
        cmd.CommandText = $"SELECT {TrackColumns},{(q.PlaylistId.HasValue ? "pi.position" : "NULL")} AS playlist_position,{smartOrder.Order} AS smart_order FROM tracks t {SortIndexHint(q, where)} {(q.PlaylistId.HasValue ? Join : smartOrder.From)} WHERE {where} ORDER BY {SortExpression(q)} LIMIT $limit OFFSET $offset";
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(q.Limit, 1, 1000000));
        cmd.Parameters.AddWithValue("$offset", Math.Max(0, q.Offset));
        using var r = cmd.ExecuteReader();
        var result = new List<Track>(); var readTrack = TrackReader(r); var position = r.GetOrdinal("playlist_position"); var smartPosition = r.GetOrdinal("smart_order");
        while (r.Read())
        {
            var track = readTrack(r);
            track.PlaylistPosition = r.IsDBNull(position) ? null : r.GetInt64(position);
            track.SmartPlaylistOrder = r.IsDBNull(smartPosition) ? null : r.GetInt64(smartPosition);
            result.Add(track);
        }
        return result;
    }
    public sealed record VisualAlbum(string Album, string Artist, bool Compilation, string ArtworkPath, string DateAdded, long TrackCount);

    /// <summary>Read selected cards together in display order, keeping the gallery's filters and album identities.</summary>
    public IReadOnlyList<Track> QueryAlbumSelection(TrackQuery query, bool groupCompilations, IReadOnlyList<VisualAlbum> albums, CancellationToken token = default)
    {
        if (albums.Count == 0) return [];
        using var c = Open();
        token.ThrowIfCancellationRequested();
        using var cancellation = token.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
        using var cmd = c.CreateCommand();
        var where = Filter(ExpandSmart(query, c), cmd);
        var names = albums.Select(a => a.Album).Distinct().ToArray();
        var collation = names.All(n => n.All(char.IsAscii)) ? "NOCASE" : "WBTUNES_NOCASE";
        cmd.Parameters.AddWithValue("$selectedAlbums", System.Text.Json.JsonSerializer.Serialize(names));
        cmd.CommandText = $"""
            SELECT {TrackColumns}, {AlbumOwner(groupCompilations)} AS owner, {AlbumCompilation(groupCompilations)} AS grouped
            FROM tracks t WHERE ({where}) AND t.album COLLATE {collation} IN (SELECT value FROM json_each($selectedAlbums))
            ORDER BY t.disc_number, t.track_number, t.title COLLATE WBTUNES_NOCASE, t.id
            """;
        var groups = new Dictionary<(string, string, bool), List<Track>>(AlbumGroupComparer.Instance);
        foreach (var album in albums) groups.Add((album.Album, album.Artist, album.Compilation), []);
        using var reader = cmd.ExecuteReader();
        var read = TrackReader(reader);
        int title = reader.GetOrdinal("album"), owner = reader.GetOrdinal("owner"), grouped = reader.GetOrdinal("grouped");
        while (reader.Read())
            if (groups.TryGetValue((reader.GetString(title), reader.GetString(owner), reader.GetBoolean(grouped)), out var songs))
                songs.Add(read(reader));
        return albums.SelectMany(a => groups[(a.Album, a.Artist, a.Compilation)]).ToArray();
    }

    public IReadOnlyList<string> QueryVisualArtists(TrackQuery query, int offset, int limit, CancellationToken cancellationToken = default)
    {
        using var c = Open();
        cancellationToken.ThrowIfCancellationRequested();
        using var cancellation = cancellationToken.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
        var q = ExpandSmart(query, c);
        using var cmd = c.CreateCommand();
        var where = Filter(q, cmd);
        const string effectiveArtist = "coalesce(nullif(trim(t.album_artist),''),t.artist)";
        cmd.CommandText = $"SELECT DISTINCT {effectiveArtist} FROM tracks t {(q.PlaylistId.HasValue ? Join : "")} WHERE {where} AND trim({effectiveArtist})<>''";
        using var reader = cmd.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read()) rows.Add(reader.GetString(0));
        // Sorted here with the comparison WBTUNES_NOCASE makes, rather than by a call into .NET for each comparison inside SQLite.
        return rows.OrderBy(name => name, StringComparer.InvariantCultureIgnoreCase).ThenBy(name => name, StringComparer.Ordinal).Skip(Math.Max(0, offset)).Take(Math.Clamp(limit, 1, 500)).ToList();
    }

    /// <param name="addedSince">When set, only albums whose first song was added at or after this stored date_added value.</param>
    public IReadOnlyList<VisualAlbum> QueryVisualAlbums(TrackQuery query, int offset, int limit, bool groupCompilations, CancellationToken cancellationToken = default, string sortBy = "Artist", string? addedSince = null)
        => ReadVisualAlbums(query, Math.Max(0, offset), Math.Clamp(limit, 1, 500), groupCompilations, cancellationToken, sortBy, addedSince);

    /// <summary>Every album <see cref="QueryVisualAlbums"/> pages through, in order. Grouping the library into albums is the slow part
    /// (about a second for 320,000 songs), so the Albums view reads the list once and pages through it itself.</summary>
    public IReadOnlyList<VisualAlbum> QueryAllVisualAlbums(TrackQuery query, bool groupCompilations, CancellationToken cancellationToken = default, string sortBy = "Artist", string? addedSince = null)
        => ReadVisualAlbums(query, 0, -1, groupCompilations, cancellationToken, sortBy, addedSince);

    /// <param name="limit">The number of albums, or -1 for all of them.</param>
    private IReadOnlyList<VisualAlbum> ReadVisualAlbums(TrackQuery query, int offset, int limit, bool groupCompilations, CancellationToken cancellationToken, string sortBy, string? addedSince)
        => GroupVisualAlbums(query, groupCompilations, cancellationToken).Order(sortBy, addedSince, offset, limit, cancellationToken);

    public VisualAlbumGroups GroupVisualAlbums(TrackQuery query, bool groupCompilations, CancellationToken cancellationToken = default)
    {
        using var c = Open();
        cancellationToken.ThrowIfCancellationRequested();
        using var cancellation = cancellationToken.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
        var q = ExpandSmart(query, c);
        using var cmd = c.CreateCommand();
        var where = Filter(q, cmd);
        var artist = AlbumOwner(groupCompilations);
        var compilation = AlbumCompilation(groupCompilations);
        // SQLite groups with its built-in NOCASE, and the groups that differ only by the case of accented letters are merged and sorted here
        // with the comparison WBTUNES_NOCASE makes. Grouping and sorting by WBTUNES_NOCASE inside SQLite called into .NET for every
        // comparison: about 1.8 s for 300,000 songs, against 0.6 s this way. The name, cover and location are those of the album's first song.
        cmd.CommandText = $"SELECT t.album,{artist} AS album_owner,{compilation} AS compilation, MIN(t.id), t.location, min(coalesce(t.date_added,'')), count(*), max(t.year) FROM tracks t {(q.PlaylistId.HasValue ? Join : "")} WHERE {where} GROUP BY t.album COLLATE NOCASE, album_owner COLLATE NOCASE, compilation";
        var merged = new Dictionary<(string, string, bool), (VisualAlbum Album, long FirstId, long Year)>(AlbumGroupComparer.Instance);
        using (var reader = cmd.ExecuteReader())
            while (reader.Read())
            {
                var album = new VisualAlbum(reader.GetString(0), reader.GetString(1), reader.GetInt64(2) != 0, reader.IsDBNull(4) ? "" : reader.GetString(4), reader.IsDBNull(5) ? "" : reader.GetString(5), reader.GetInt64(6));
                var firstId = reader.GetInt64(3); var year = reader.IsDBNull(7) ? 0 : reader.GetInt64(7);
                var key = (album.Album, album.Artist, album.Compilation);
                if (merged.TryGetValue(key, out var same))
                {
                    var first = firstId < same.FirstId ? album : same.Album;
                    album = first with { DateAdded = string.CompareOrdinal(album.DateAdded, same.Album.DateAdded) < 0 ? album.DateAdded : same.Album.DateAdded, TrackCount = album.TrackCount + same.Album.TrackCount };
                    firstId = Math.Min(firstId, same.FirstId); year = Math.Max(year, same.Year);
                }
                merged[key] = (album, firstId, year);
            }
        cancellationToken.ThrowIfCancellationRequested();
        return new VisualAlbumGroups(merged.Values.ToArray());
    }

    public sealed class VisualAlbumGroups
    {
        readonly (VisualAlbum Album, long FirstId, long Year)[] groups;
        internal VisualAlbumGroups((VisualAlbum Album, long FirstId, long Year)[] groups) => this.groups = groups;

        public IReadOnlyList<VisualAlbum> Order(string sortBy, string? addedSince = null, int offset = 0, int limit = -1, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = StringComparer.InvariantCultureIgnoreCase;
            var found = addedSince == null ? groups : groups.Where(x => string.CompareOrdinal(x.Album.DateAdded, addedSince) >= 0);
            var ordered = sortBy switch
            {
                "Album" => found.OrderBy(x => x.Album.Album, text).ThenBy(x => x.Album.Artist, text),
                "Tracks" => found.OrderByDescending(x => x.Album.TrackCount).ThenBy(x => x.Album.Artist, text).ThenBy(x => x.Album.Album, text),
                "Year" => found.OrderByDescending(x => x.Year).ThenBy(x => x.Album.Artist, text).ThenBy(x => x.Album.Album, text),
                "RecentlyAdded" => found.OrderByDescending(x => x.Album.DateAdded, StringComparer.Ordinal).ThenBy(x => x.Album.Artist, text).ThenBy(x => x.Album.Album, text),
                _ => found.OrderBy(x => x.Album.Artist, text).ThenBy(x => x.Album.Album, text)
            };
            var rows = ordered.ThenBy(x => x.Album.Compilation).ThenBy(x => x.FirstId).Select(x => x.Album).Skip(offset);
            var result = (limit < 0 ? rows : rows.Take(limit)).ToList();
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
    }
    /// <summary>Albums are one when their names and owners match as WBTUNES_NOCASE matches them.</summary>
    private sealed class AlbumGroupComparer : IEqualityComparer<(string Album, string Owner, bool Compilation)>
    {
        public static readonly AlbumGroupComparer Instance = new();
        public bool Equals((string Album, string Owner, bool Compilation) x, (string Album, string Owner, bool Compilation) y)
            => x.Compilation == y.Compilation && StringComparer.InvariantCultureIgnoreCase.Equals(x.Album, y.Album) && StringComparer.InvariantCultureIgnoreCase.Equals(x.Owner, y.Owner);
        public int GetHashCode((string Album, string Owner, bool Compilation) x)
            => HashCode.Combine(StringComparer.InvariantCultureIgnoreCase.GetHashCode(x.Album), StringComparer.InvariantCultureIgnoreCase.GetHashCode(x.Owner), x.Compilation);
    }

    public sealed record AlbumBlockStats(string Album, string Owner, bool Compilation, long Tracks, long DurationMs, int Year);

    /// <summary>The song count, length and year of each named album within what the query matches, however the song list pages it.</summary>
    public IReadOnlyList<AlbumBlockStats> GetAlbumBlockStats(TrackQuery query, bool groupCompilations, IReadOnlyCollection<string> albums, CancellationToken cancellationToken = default)
    {
        if (albums.Count == 0) return Array.Empty<AlbumBlockStats>();
        using var c = Open();
        cancellationToken.ThrowIfCancellationRequested();
        using var cancellation = cancellationToken.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
        var q = ExpandSmart(query, c);
        using var cmd = c.CreateCommand();
        var where = Filter(q, cmd);
        cmd.CommandText = $"SELECT t.album,{AlbumOwner(groupCompilations)} AS album_owner,{AlbumCompilation(groupCompilations)} AS compilation,count(*),sum(t.duration_ms),max(t.year) FROM tracks t {(q.PlaylistId.HasValue ? Join : "")} WHERE {where} AND t.album COLLATE NOCASE IN (SELECT value FROM json_each($block_albums)) GROUP BY t.album COLLATE WBTUNES_NOCASE, album_owner COLLATE WBTUNES_NOCASE, compilation";
        cmd.Parameters.AddWithValue("$block_albums", System.Text.Json.JsonSerializer.Serialize(albums.Distinct(StringComparer.OrdinalIgnoreCase)));
        using var reader = cmd.ExecuteReader();
        var rows = new List<AlbumBlockStats>();
        while (reader.Read()) rows.Add(new AlbumBlockStats(reader.IsDBNull(0) ? "" : reader.GetString(0), reader.IsDBNull(1) ? "" : reader.GetString(1), reader.GetInt64(2) != 0, reader.GetInt64(3), reader.IsDBNull(4) ? 0 : reader.GetInt64(4), reader.IsDBNull(5) ? 0 : (int)reader.GetInt64(5)));
        return rows;
    }

    /// <summary>One row per named album in the whole library, for Discover. Albums are grouped as in the Albums view.</summary>
    public IReadOnlyList<AlbumSummary> ReadAlbumSummaries(bool groupCompilations, CancellationToken cancellationToken = default)
    {
        using var c = Open();
        cancellationToken.ThrowIfCancellationRequested();
        using var cancellation = cancellationToken.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT t.album,{AlbumOwner(groupCompilations)} AS album_owner,{AlbumCompilation(groupCompilations)} AS compilation,max(nullif(trim(t.album_artist),'')),count(*),sum(CASE WHEN t.imported_plays+t.local_plays>0 THEN 1 ELSE 0 END),max(max(coalesce(t.last_played,''),coalesce(t.local_last_played,''))),min(nullif(t.date_added,'')),max(t.year),min(t.id) FROM tracks t WHERE trim(t.album)<>'' AND t.id NOT IN (SELECT id FROM tracks WHERE media_category<>'music') GROUP BY t.album COLLATE NOCASE, album_owner COLLATE NOCASE, compilation";
        using var r = cmd.ExecuteReader();
        // Grouped by NOCASE in SQLite and merged here, as ReadVisualAlbums does and for the same reason.
        var merged = new Dictionary<(string, string, bool), (AlbumSummary Album, string AlbumArtist)>(AlbumGroupComparer.Instance);
        string Text(int column) => r.IsDBNull(column) ? "" : r.GetString(column);
        static string Later(string a, string b) => string.CompareOrdinal(a, b) >= 0 ? a : b;
        while (r.Read())
        {
            var album = new AlbumSummary(Text(0), Text(1), r.GetInt64(2) != 0, "", r.GetInt64(4), r.IsDBNull(5) ? 0 : r.GetInt64(5), Text(6), Text(7), r.IsDBNull(8) ? 0 : (int)r.GetInt64(8), r.GetInt64(9));
            var albumArtist = Text(3);
            var key = (album.Album, album.Owner, album.Compilation);
            if (merged.TryGetValue(key, out var same))
            {
                var other = same.Album; var first = album.FirstTrackId < other.FirstTrackId ? album : other;
                album = first with
                {
                    Tracks = album.Tracks + other.Tracks, PlayedTracks = album.PlayedTracks + other.PlayedTracks, LastPlayed = Later(album.LastPlayed, other.LastPlayed),
                    DateAdded = album.DateAdded == "" ? other.DateAdded : other.DateAdded == "" ? album.DateAdded : string.CompareOrdinal(album.DateAdded, other.DateAdded) < 0 ? album.DateAdded : other.DateAdded,
                    Year = Math.Max(album.Year, other.Year), FirstTrackId = Math.Min(album.FirstTrackId, other.FirstTrackId)
                };
                albumArtist = Later(albumArtist, same.AlbumArtist);
            }
            merged[key] = (album, albumArtist);
        }
        var text = StringComparer.InvariantCultureIgnoreCase;
        return merged.Values.Select(x => x.Album with { Artist = x.Album.Compilation ? (x.AlbumArtist.Length > 0 ? x.AlbumArtist : "Various artists") : x.Album.Owner })
            .OrderBy(x => x.Album, text).ThenBy(x => x.Owner, text).ThenBy(x => x.Compilation).ToList();
    }

    /// <summary>Everything the search index needs from every track, read in one pass.</summary>
    public IReadOnlyList<SearchRow> ReadSearchRows(CancellationToken cancellationToken = default)
        => EnumerateSearchRows(cancellationToken).ToList();

    // Let the index share repeated artist and album names as SQLite yields them.
    // Materializing all rows first would keep a second copy alive throughout the build.
    public LibrarySearchIndex BuildSearchIndex(bool groupCompilations, CancellationToken cancellationToken = default)
        => new(EnumerateSearchRows(cancellationToken), groupCompilations);

    IEnumerable<SearchRow> EnumerateSearchRows(CancellationToken cancellationToken)
    {
        using var c = Open();
        cancellationToken.ThrowIfCancellationRequested();
        using var cancellation = cancellationToken.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id,title,artist,album_artist,album,compilation,imported_plays+local_plays,duration_ms FROM tracks";
        using var r = cmd.ExecuteReader();
        string Text(int column) => r.IsDBNull(column) ? "" : r.GetString(column);
        while (r.Read()) yield return new SearchRow(r.GetInt64(0), Text(1), Text(2), Text(3), Text(4), !r.IsDBNull(5) && r.GetInt64(5) != 0, r.IsDBNull(6) ? 0 : r.GetInt64(6), r.IsDBNull(7) ? 0 : r.GetInt64(7));
    }

    /// <summary>Builds a lightweight playback queue for the entire matching view, independent of page offset/size.</summary>
    public IReadOnlyList<QueueEntry> QueryQueue(TrackQuery query)
    {
        using var c = Open();
        var q = ExpandSmart(query, c);
        using var cmd = c.CreateCommand();
        var where = Filter(q, cmd); var smartOrder = SmartOrderSource(q, cmd);
        cmd.CommandText = $"SELECT t.id,{(q.PlaylistId.HasValue ? "pi.position" : "NULL")} AS playlist_position FROM tracks t {(q.PlaylistId.HasValue ? Join : smartOrder.From)} WHERE {where} ORDER BY {SortExpression(q)} LIMIT 1000000";
        using var r = cmd.ExecuteReader();
        var result = new List<QueueEntry>();
        while (r.Read())
            result.Add(new(r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1)));
        return result;
    }
    public Track? GetTrack(long id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {TrackColumns} FROM tracks t WHERE t.id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadTrack(r) : null;
    }
    public long CountTracks(TrackQuery? query = null)
    {
        using var c = Open();
        var q = ExpandSmart(query ?? new(), c);
        using var cmd = c.CreateCommand();
        var where = Filter(q, cmd);
        cmd.CommandText = $"SELECT count(*) FROM tracks t {(q.PlaylistId.HasValue ? Join : "")} WHERE {where}";
        return (long)cmd.ExecuteScalar()!;
    }
    public bool HasMatchingTracks(TrackQuery query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var c = Open();
        using var cancellation = cancellationToken.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
        var q = ExpandSmart(query, c);
        using var cmd = c.CreateCommand();
        var where = Filter(q, cmd);
        cmd.CommandText = $"SELECT EXISTS(SELECT 1 FROM tracks t {(q.PlaylistId.HasValue ? Join : "")} WHERE {where})";
        cancellationToken.ThrowIfCancellationRequested();
        return (long)cmd.ExecuteScalar()! != 0;
    }
    public LibrarySummary GetSummary(TrackQuery? query = null, CancellationToken cancellationToken = default)
    {
        using var c = Open();
        cancellationToken.ThrowIfCancellationRequested(); using var cancellation = cancellationToken.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
        var q = ExpandSmart(query ?? new(), c);
        using var cmd = c.CreateCommand();
        var where = Filter(q, cmd);
        cmd.CommandText = $"SELECT count(*),coalesce(sum(t.file_size_bytes),0),coalesce(sum(t.duration_ms),0) FROM tracks t {(q.PlaylistId.HasValue ? Join : "")} WHERE {where}";
        using var r = cmd.ExecuteReader();
        r.Read();
        return new(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2));
    }
    public IReadOnlyDictionary<string, long> GetGroupCounts(string field, TrackQuery? query = null, CancellationToken cancellationToken = default)
    {
        var column = field switch
        {
            "Album" => "t.album", "Artist" => "t.artist", "AlbumArtist" => "t.album_artist", "Genre" => "t.genre", "Composer" => "t.composer", "Grouping" => "t.grouping_name",
            "Year" => "t.year", "Rating" => "t.rating", "PlayCount" => "t.imported_plays+t.local_plays", "SkipCount" => "t.skip_count", "Compilation" => "CASE WHEN t.compilation!=0 THEN 'Yes' ELSE 'No' END", "Enabled" => "CASE WHEN t.enabled!=0 THEN 'Yes' ELSE 'No' END", "Kind" => "t.kind", "DateAdded" => "substr(coalesce(t.date_added,''),1,10)",
            _ => throw new ArgumentException("Unsupported group field", nameof(field))
        };
        using var c = Open();
        cancellationToken.ThrowIfCancellationRequested(); using var cancellation = cancellationToken.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle)); var q = ExpandSmart(query ?? new(), c); using var cmd = c.CreateCommand(); var where = Filter(q, cmd);
        cmd.CommandText = $"SELECT CAST({column} AS TEXT),count(*) FROM tracks t {(q.PlaylistId.HasValue ? Join : "")} WHERE {where} GROUP BY {column}";
        using var r = cmd.ExecuteReader(); var result = new Dictionary<string, long>(StringComparer.Ordinal);
        while (r.Read()) result[r.IsDBNull(0) ? "" : r.GetString(0)] = r.GetInt64(1);
        return result;
    }
    public IReadOnlyList<string> GetFacets(string field, TrackQuery? query = null, CancellationToken cancellationToken = default)
    {
        if (!Fields.TryGetValue(field, out var col) || !new[] { "title", "artist", "album", "genre", "composer", "grouping_name", "album_artist", "year", "rating", "kind", "track_number", "disc_number", "date_added", "skip_count", "compilation", "enabled", "max(coalesce(t.last_played,''),coalesce(t.local_last_played,''))", "(t.imported_plays+t.local_plays)" }.Contains(col))
            throw new ArgumentException("Unsupported browser field", nameof(field));
        using var c = Open();
        cancellationToken.ThrowIfCancellationRequested(); using var cancellation = cancellationToken.Register(() => SQLitePCL.raw.sqlite3_interrupt(c.Handle));
        var q = ExpandSmart(query ?? new(), c);
        using var cmd = c.CreateCommand();
        var where = Filter(q, cmd);
        var expression = col switch
        {
            "(t.imported_plays+t.local_plays)" => col,
            "album_artist" => "coalesce(nullif(trim(t.album_artist),''),t.artist)",
            "compilation" => "CASE WHEN t.compilation!=0 THEN 'Yes' ELSE 'No' END",
            "enabled" => "CASE WHEN t.enabled!=0 THEN 'Yes' ELSE 'No' END",
            "year" => "CASE WHEN t.year=0 THEN 'Unknown' ELSE CAST(t.year AS TEXT) END",
            "max(coalesce(t.last_played,''),coalesce(t.local_last_played,''))" => "CASE WHEN " + col + "='' THEN 'Never' ELSE substr(" + col + ",1,10) END",
            "date_added" => "CASE WHEN coalesce(t.date_added,'')='' THEN 'Unknown' ELSE substr(t.date_added,1,10) END",
            _ => "t." + col
        };
        var numeric = new[] { "year", "rating", "track_number", "disc_number", "skip_count", "(t.imported_plays+t.local_plays)" }.Contains(col);
        // Text lists de-duplicate with SQLite's built-in NOCASE (which can use the column indexes) and are then merged and sorted in .NET with the
        // same culture-aware comparison WBTUNES_NOCASE uses. Running that .NET collation inside SQLite meant a callback for every comparison.
        cmd.CommandText = $"SELECT DISTINCT {(numeric ? $"CAST({expression} AS TEXT)" : expression + " COLLATE NOCASE")} FROM tracks t {(q.PlaylistId.HasValue ? Join : "")} WHERE {where}{(numeric ? $" ORDER BY {expression}" : "")}";
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read())
            if (!r.IsDBNull(0)) list.Add(r.GetString(0));
        if (numeric) return list;
        var seen = new HashSet<string>(StringComparer.InvariantCultureIgnoreCase);
        list.RemoveAll(value => !seen.Add(value));
        list.Sort(StringComparer.InvariantCultureIgnoreCase);
        return list;
    }
    public void SaveTrack(Track t)
    {
        using var c = Open();
        using var read = c.CreateCommand(); read.CommandText = $"SELECT {TrackColumns} FROM tracks t WHERE t.id=$id"; read.Parameters.AddWithValue("$id", t.Id);
        Track previous; using (var reader = read.ExecuteReader()) { if (!reader.Read()) return; previous = ReadTrack(reader); }
        using var fieldsRead = c.CreateCommand(); fieldsRead.CommandText = "SELECT edited_fields_json FROM tracks WHERE id=$id"; fieldsRead.Parameters.AddWithValue("$id", t.Id);
        var edited = JsonSerializer.Deserialize<HashSet<string>>(Convert.ToString(fieldsRead.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "[]") ?? new(StringComparer.Ordinal);
        foreach (var (name, before, after) in EditableValues(previous, t)) if (!Equals(before, after)) edited.Add(name);
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
        UPDATE tracks SET title=$title,artist=$artist,album_artist=$albumArtist,album=$album,genre=$genre,composer=$composer,
        grouping_name=$grouping,sort_title=$sortTitle,sort_artist=$sortArtist,sort_album=$sortAlbum,sort_album_artist=$sortAlbumArtist,sort_composer=$sortComposer,track_number=$track,track_count=$trackCount,disc_number=$disc,disc_count=$discCount,
        year=$year,rating=$rating,location=$location,source_location=$sourceLocation,comments=$comments,compilation=$compilation,enabled=$enabled,media_category=$mediaCategory,locally_edited=1,edited_fields_json=$editedFields WHERE id=$id
        """;
        TrackParameters(cmd, t);
        cmd.Parameters.AddWithValue("$mediaCategory", MediaCategories.IsValid(t.MediaCategory) ? t.MediaCategory : previous.MediaCategory);
        cmd.Parameters.AddWithValue("$sourceLocation", t.SourceLocation ?? "");
        cmd.Parameters.AddWithValue("$editedFields", JsonSerializer.Serialize(edited));
        cmd.Parameters.AddWithValue("$id", t.Id);
        cmd.ExecuteNonQuery();
    }
    private static IEnumerable<(string Name, object? Before, object? After)> EditableValues(Track a, Track b)
    {
        yield return ("title", a.Title, b.Title); yield return ("artist", a.Artist, b.Artist); yield return ("album_artist", a.AlbumArtist, b.AlbumArtist); yield return ("album", a.Album, b.Album);
        yield return ("genre", a.Genre, b.Genre); yield return ("composer", a.Composer, b.Composer); yield return ("grouping_name", a.Grouping, b.Grouping);
        yield return ("sort_title", a.SortTitle, b.SortTitle); yield return ("sort_artist", a.SortArtist, b.SortArtist); yield return ("sort_album", a.SortAlbum, b.SortAlbum); yield return ("sort_album_artist", a.SortAlbumArtist, b.SortAlbumArtist); yield return ("sort_composer", a.SortComposer, b.SortComposer);
        yield return ("track_number", a.TrackNumber, b.TrackNumber); yield return ("track_count", a.TrackCount, b.TrackCount); yield return ("disc_number", a.DiscNumber, b.DiscNumber); yield return ("disc_count", a.DiscCount, b.DiscCount); yield return ("year", a.Year, b.Year); yield return ("rating", a.Rating, b.Rating); yield return ("location", a.Location, b.Location); yield return ("comments", a.Comments, b.Comments); yield return ("compilation", a.Compilation, b.Compilation); yield return ("enabled", a.Enabled, b.Enabled);
        if (MediaCategories.IsValid(b.MediaCategory)) yield return ("media_category", a.MediaCategory, b.MediaCategory);
    }
    private static void TrackParameters(SqliteCommand cmd, Track t)
    {
        foreach (var (name, value) in new (string, object)[] { ("title", t.Title), ("artist", t.Artist), ("albumArtist", t.AlbumArtist), ("album", t.Album), ("genre", t.Genre), ("composer", t.Composer), ("grouping", t.Grouping), ("sortTitle", t.SortTitle), ("sortArtist", t.SortArtist), ("sortAlbum", t.SortAlbum), ("sortAlbumArtist", t.SortAlbumArtist), ("sortComposer", t.SortComposer), ("track", t.TrackNumber), ("trackCount", t.TrackCount), ("disc", t.DiscNumber), ("discCount", t.DiscCount), ("year", t.Year), ("rating", Math.Clamp(t.Rating, 0, 100)), ("location", t.Location), ("comments", t.Comments), ("compilation", t.Compilation ? 1 : 0), ("enabled", t.Enabled ? 1 : 0) })
            cmd.Parameters.AddWithValue("$" + name, value ?? "");
    }
    public bool HasOtherTrackAtLocation(string path, IReadOnlyCollection<long> selectedIds)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id FROM tracks WHERE location=$path COLLATE NOCASE";
        cmd.Parameters.AddWithValue("$path", Path.GetFullPath(path));
        var selected = selectedIds.ToHashSet(); using var reader = cmd.ExecuteReader();
        while (reader.Read()) if (!selected.Contains(reader.GetInt64(0))) return true;
        return false;
    }
    public void RemoveTracks(IEnumerable<long> trackIds)
    {
        using var c = Open(); using var tx = c.BeginTransaction(); using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR IGNORE INTO deleted_tracks(library_id,persistent_id) SELECT library_id,persistent_id FROM tracks WHERE id=$id AND library_id<>'local';
            INSERT OR IGNORE INTO deleted_tracks(library_id,persistent_id) SELECT library_id,persistent_id FROM import_track_aliases WHERE track_id=$id AND library_id NOT LIKE 'share:%';
            DELETE FROM playlist_items WHERE track_id=$id;
            DELETE FROM import_track_aliases WHERE track_id=$id;
            DELETE FROM tracks WHERE id=$id;
            """;
        cmd.Parameters.AddWithValue("$id", 0L);
        foreach (var id in trackIds.Distinct()) { cmd.Parameters["$id"].Value = id; cmd.ExecuteNonQuery(); }
        tx.Commit();
    }
    public bool HasTrackAtLocation(string path)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM tracks WHERE location=$path COLLATE NOCASE LIMIT 1";
        cmd.Parameters.AddWithValue("$path", Path.GetFullPath(path)); return cmd.ExecuteScalar() != null;
    }
    public long? FindSharedTrackId(string remoteLibraryId, long remoteTrackId)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT track_id FROM import_track_aliases WHERE library_id=$library AND persistent_id=$id";
        cmd.Parameters.AddWithValue("$library", "share:" + remoteLibraryId); cmd.Parameters.AddWithValue("$id", remoteTrackId.ToString(CultureInfo.InvariantCulture));
        return cmd.ExecuteScalar() is long id ? id : null;
    }
    public bool HasSharedTrack(string remoteLibraryId, long remoteTrackId) => FindSharedTrackId(remoteLibraryId, remoteTrackId).HasValue;
    /// <summary>Whether the track a remote ID was copied to is still that song. The other library can reuse an ID for a different song, so the ID alone proves nothing; the second test keeps a copy recognised after its title is edited here.</summary>
    const string SharedAliasIsSameSong = "((t.title=$title COLLATE NOCASE AND t.artist=$artist COLLATE NOCASE) OR (t.track_number=$track AND $duration>0 AND t.duration_ms>0 AND abs(t.duration_ms-$duration)<=2000 AND (t.artist=$artist COLLATE NOCASE OR t.album=$album COLLATE NOCASE)))";
    /// <summary>Maps remote tracks to the local track they duplicate: one copied from that remote track earlier that is still the same song, or one with the same title, artist, album and position and about the same length.</summary>
    public IReadOnlyDictionary<long, long> FindExistingSharedTracks(string remoteLibraryId, IEnumerable<(long RemoteTrackId, Track Metadata)> remoteTracks)
    {
        var found = new Dictionary<long, long>();
        using var c = Open(); using var alias = c.CreateCommand(); using var same = c.CreateCommand();
        alias.CommandText = "SELECT a.track_id FROM import_track_aliases a JOIN tracks t ON t.id=a.track_id WHERE a.library_id=$library AND a.persistent_id=$id AND " + SharedAliasIsSameSong;
        alias.Parameters.AddWithValue("$library", "share:" + remoteLibraryId); var aliasId = alias.Parameters.Add("$id", SqliteType.Text);
        var aliasTitle = alias.Parameters.Add("$title", SqliteType.Text); var aliasArtist = alias.Parameters.Add("$artist", SqliteType.Text); var aliasAlbum = alias.Parameters.Add("$album", SqliteType.Text); var aliasTrack = alias.Parameters.Add("$track", SqliteType.Integer); var aliasDuration = alias.Parameters.Add("$duration", SqliteType.Integer);
        same.CommandText = "SELECT id FROM tracks WHERE title=$title COLLATE NOCASE AND artist=$artist COLLATE NOCASE AND album=$album COLLATE NOCASE AND track_number=$track AND ($disc=0 OR disc_number=0 OR disc_number=$disc) AND ($duration=0 OR duration_ms=0 OR abs(duration_ms-$duration)<=2000) ORDER BY id LIMIT 1";
        var title = same.Parameters.Add("$title", SqliteType.Text); var artist = same.Parameters.Add("$artist", SqliteType.Text); var album = same.Parameters.Add("$album", SqliteType.Text);
        var track = same.Parameters.Add("$track", SqliteType.Integer); var disc = same.Parameters.Add("$disc", SqliteType.Integer); var duration = same.Parameters.Add("$duration", SqliteType.Integer);
        foreach (var (remoteId, metadata) in remoteTracks)
        {
            aliasId.Value = remoteId.ToString(CultureInfo.InvariantCulture); aliasTitle.Value = metadata.Title ?? ""; aliasArtist.Value = metadata.Artist ?? ""; aliasAlbum.Value = metadata.Album ?? ""; aliasTrack.Value = metadata.TrackNumber; aliasDuration.Value = metadata.DurationMs;
            if (alias.ExecuteScalar() is long copied) { found[remoteId] = copied; continue; }
            if (string.IsNullOrWhiteSpace(metadata.Title)) continue;
            title.Value = metadata.Title; artist.Value = metadata.Artist ?? ""; album.Value = metadata.Album ?? ""; track.Value = metadata.TrackNumber; disc.Value = metadata.DiscNumber; duration.Value = metadata.DurationMs;
            if (same.ExecuteScalar() is long match) found[remoteId] = match;
        }
        return found;
    }
    /// <summary>Points a local track at a newly copied file and takes the remote details, keeping its identity, rating, plays and playlist entries.</summary>
    public void OverwriteSharedTrack(string remoteLibraryId, long remoteTrackId, long localTrackId, Track source, string location)
    {
        var t = GetTrack(localTrackId) ?? throw new InvalidOperationException("The local track no longer exists.");
        t.Title = source.Title; t.Artist = source.Artist; t.AlbumArtist = source.AlbumArtist; t.Album = source.Album; t.Genre = source.Genre; t.Composer = source.Composer; t.Grouping = source.Grouping;
        t.SortTitle = source.SortTitle; t.SortArtist = source.SortArtist; t.SortAlbum = source.SortAlbum; t.SortAlbumArtist = source.SortAlbumArtist; t.SortComposer = source.SortComposer;
        t.TrackNumber = source.TrackNumber; t.TrackCount = source.TrackCount; t.DiscNumber = source.DiscNumber; t.DiscCount = source.DiscCount; t.Year = source.Year; t.Comments = source.Comments; t.Compilation = source.Compilation;
        t.Location = Path.GetFullPath(location); t.SourceLocation = t.Location;
        SaveTrack(t);
        using var c = Open(); using var tx = c.BeginTransaction(); using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE tracks SET duration_ms=$duration,file_size_bytes=$size,kind=$kind,date_added=$added WHERE id=$id;
            INSERT INTO track_raw_metadata(track_id,raw_metadata) VALUES($id,json_object('Bit Rate',$bitRate,'Sample Rate',$sampleRate))
            ON CONFLICT(track_id) DO UPDATE SET raw_metadata=json_set(raw_metadata,'$."Bit Rate"',$bitRate,'$."Sample Rate"',$sampleRate) WHERE json_valid(raw_metadata);
            UPDATE tracks SET bit_rate=$bitRate,sample_rate=$sampleRate WHERE id=$id AND EXISTS
              (SELECT 1 FROM track_raw_metadata WHERE track_id=$id AND json_valid(raw_metadata));
            """;
        cmd.Parameters.AddWithValue("$duration", source.DurationMs); cmd.Parameters.AddWithValue("$size", new FileInfo(t.Location).Length); cmd.Parameters.AddWithValue("$kind", source.Kind ?? "");
        cmd.Parameters.AddWithValue("$added", D(DateTime.UtcNow)); cmd.Parameters.AddWithValue("$bitRate", Math.Max(0, source.BitRateKbps)); cmd.Parameters.AddWithValue("$sampleRate", Math.Max(0, source.SampleRate)); cmd.Parameters.AddWithValue("$id", localTrackId);
        cmd.ExecuteNonQuery();
        using var alias = c.CreateCommand(); alias.Transaction = tx;
        alias.CommandText = "INSERT OR REPLACE INTO import_track_aliases(library_id,persistent_id,track_id) VALUES($library,$id,$track)";
        alias.Parameters.AddWithValue("$library", "share:" + remoteLibraryId); alias.Parameters.AddWithValue("$id", remoteTrackId.ToString(CultureInfo.InvariantCulture)); alias.Parameters.AddWithValue("$track", localTrackId);
        alias.ExecuteNonQuery(); tx.Commit();
    }
    /// <summary>Adds a further copy of a remote track as its own local track. The remote track stays associated with the first copy.</summary>
    public long AddSharedTrackCopy(string remoteLibraryId, long remoteTrackId, Track track)
    {
        using var c = Open(); using var tx = c.BeginTransaction();
        track.DateAdded = DateTime.UtcNow;
        var id = AddTrack(c, tx, track);
        using var alias = c.CreateCommand(); alias.Transaction = tx;
        alias.CommandText = "INSERT OR IGNORE INTO import_track_aliases(library_id,persistent_id,track_id) VALUES($library,$id,$track)";
        alias.Parameters.AddWithValue("$library", "share:" + remoteLibraryId); alias.Parameters.AddWithValue("$id", remoteTrackId.ToString(CultureInfo.InvariantCulture)); alias.Parameters.AddWithValue("$track", id);
        alias.ExecuteNonQuery(); tx.Commit(); return id;
    }
    public long AddSharedTrack(string remoteLibraryId, long remoteTrackId, Track track)
    {
        using var c = Open(); using var tx = c.BeginTransaction();
        using var lookup = c.CreateCommand(); lookup.Transaction = tx;
        lookup.CommandText = "SELECT a.track_id FROM import_track_aliases a JOIN tracks t ON t.id=a.track_id WHERE a.library_id=$library AND a.persistent_id=$id AND " + SharedAliasIsSameSong;
        lookup.Parameters.AddWithValue("$library", "share:" + remoteLibraryId); lookup.Parameters.AddWithValue("$id", remoteTrackId.ToString(CultureInfo.InvariantCulture));
        lookup.Parameters.AddWithValue("$title", track.Title ?? ""); lookup.Parameters.AddWithValue("$artist", track.Artist ?? ""); lookup.Parameters.AddWithValue("$album", track.Album ?? ""); lookup.Parameters.AddWithValue("$track", track.TrackNumber); lookup.Parameters.AddWithValue("$duration", track.DurationMs);
        if (lookup.ExecuteScalar() is long existing) { tx.Commit(); return existing; }
        // Date Added records when the copy joined this library, not when the remote library first added the track.
        track.DateAdded = DateTime.UtcNow;
        var id = AddTrack(c, tx, track);
        // Any alias still here belongs to a different song that once had this remote ID, so the new track takes it over.
        lookup.CommandText = "INSERT OR REPLACE INTO import_track_aliases(library_id,persistent_id,track_id) VALUES($library,$id,$track)";
        lookup.Parameters.Clear(); lookup.Parameters.AddWithValue("$library", "share:" + remoteLibraryId); lookup.Parameters.AddWithValue("$id", remoteTrackId.ToString(CultureInfo.InvariantCulture));
        lookup.Parameters.AddWithValue("$track", id); lookup.ExecuteNonQuery(); tx.Commit(); return id;
    }
    public long AddTrack(Track t)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var id = AddTrack(c, tx, t);
        tx.Commit();
        return id;
    }
    private long AddTrack(SqliteConnection c, SqliteTransaction tx, Track t)
    {
        using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        // A local file is imported only once; converted files have a different path.
        var sourcePath = string.IsNullOrWhiteSpace(t.SourceLocation) ? Path.GetFullPath(t.Location) : Path.GetFullPath(t.SourceLocation);
        cmd.CommandText = "SELECT id FROM tracks WHERE location COLLATE NOCASE IN ($p,$source) OR (source_location<>'' AND source_location COLLATE NOCASE IN ($p,$source)) LIMIT 1";
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(t.Location));
        cmd.Parameters.AddWithValue("$source", sourcePath);
        if (cmd.ExecuteScalar() is long existing)
            return existing;
        cmd.Parameters.Clear();
        cmd.CommandText = """
        INSERT INTO tracks(library_id,persistent_id,title,artist,album_artist,album,genre,composer,grouping_name,sort_title,sort_artist,sort_album,sort_album_artist,sort_composer,
        track_number,track_count,disc_number,disc_count,year,rating,location,source_location,comments,compilation,enabled,duration_ms,file_size_bytes,kind,date_added,imported_plays,locally_edited,media_category,bit_rate,sample_rate)
        VALUES('local',$pid,$title,$artist,$albumArtist,$album,$genre,$composer,$grouping,$sortTitle,$sortArtist,$sortAlbum,$sortAlbumArtist,$sortComposer,$track,$trackCount,$disc,$discCount,$year,$rating,
        $location,$sourceLocation,$comments,$compilation,$enabled,$duration,$fileSize,$kind,$added,$plays,1,$mediaCategory,$bitRate,$sampleRate);SELECT last_insert_rowid();
        """;
        t.Location = Path.GetFullPath(t.Location);
        TrackParameters(cmd, t);
        // A shared copy keeps its sender's category; a file from disk is classified by its format.
        cmd.Parameters.AddWithValue("$mediaCategory", t.MediaCategory != MediaCategories.Music && MediaCategories.IsValid(t.MediaCategory) ? t.MediaCategory : MediaCategories.ForNewFile(t.Location, t.Kind ?? ""));
        cmd.Parameters.AddWithValue("$pid", string.IsNullOrEmpty(t.PersistentId) ? Guid.NewGuid().ToString("N") : t.PersistentId);
        cmd.Parameters.AddWithValue("$sourceLocation", string.IsNullOrWhiteSpace(t.SourceLocation) ? t.Location : Path.GetFullPath(t.SourceLocation));
        cmd.Parameters.AddWithValue("$duration", t.DurationMs);
        if (t.FileSizeBytes <= 0 && File.Exists(t.Location)) t.FileSizeBytes = new FileInfo(t.Location).Length;
        cmd.Parameters.AddWithValue("$fileSize", t.FileSizeBytes);
        cmd.Parameters.AddWithValue("$kind", t.Kind);
        cmd.Parameters.AddWithValue("$raw", JsonSerializer.Serialize(new Dictionary<string, int> { ["Bit Rate"] = Math.Max(0, t.BitRateKbps), ["Sample Rate"] = Math.Max(0, t.SampleRate) }));
        cmd.Parameters.AddWithValue("$bitRate", Math.Max(0, t.BitRateKbps)); cmd.Parameters.AddWithValue("$sampleRate", Math.Max(0, t.SampleRate));
        cmd.Parameters.AddWithValue("$added", D(t.DateAdded ?? DateTime.UtcNow));
        cmd.Parameters.AddWithValue("$plays", t.PlayCount);
        var id = (long)cmd.ExecuteScalar()!;
        cmd.CommandText = UpsertRawMetadata;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        return id;
    }
    public IReadOnlyList<long> UpsertLocalTracks(IEnumerable<Track> tracks)
    {
        using var c = Open(); using var tx = c.BeginTransaction(); var ids = new List<long>();
        foreach (var track in tracks) ids.Add(AddTrack(c, tx, track));
        tx.Commit(); return ids;
    }
    /// <summary>Records that a track's import source was moved to its managed location, so the old path no longer identifies it.</summary>
    public void ForgetMovedSource(string source, string destination)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE tracks SET source_location=$destination WHERE location=$destination COLLATE NOCASE AND source_location=$source COLLATE NOCASE";
        cmd.Parameters.AddWithValue("$source", Path.GetFullPath(source)); cmd.Parameters.AddWithValue("$destination", Path.GetFullPath(destination));
        cmd.ExecuteNonQuery();
    }
    public long? FindTrackIdByLocation(string path)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id FROM tracks WHERE location=$path COLLATE NOCASE OR (source_location<>'' AND source_location=$path COLLATE NOCASE) LIMIT 1";
        cmd.Parameters.AddWithValue("$path", Path.GetFullPath(path));
        return cmd.ExecuteScalar() is long id ? id : null;
    }
    public bool ContainsLocation(string path)
    {
        using var c = Open(); using var cmd = c.CreateCommand(); cmd.CommandText = "SELECT 1 FROM tracks WHERE location=$p COLLATE NOCASE OR (source_location<>'' AND source_location=$p COLLATE NOCASE) LIMIT 1"; cmd.Parameters.AddWithValue("$p", Path.GetFullPath(path)); return cmd.ExecuteScalar() != null;
    }
    public IReadOnlySet<string> ExistingLocations(IEnumerable<string> paths)
    {
        var fullPaths = paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase); using var c = Open();
        for (var offset = 0; offset < fullPaths.Length; offset += 500)
        {
            var batch = fullPaths.Skip(offset).Take(500).ToArray(); using var cmd = c.CreateCommand();
            var parameters = batch.Select((_, i) => "$p" + i).ToArray();
            for (var i = 0; i < batch.Length; i++) cmd.Parameters.AddWithValue(parameters[i], batch[i]);
              cmd.CommandText = $"SELECT location,source_location FROM tracks WHERE location COLLATE NOCASE IN ({string.Join(',', parameters)}) OR (source_location<>'' AND source_location COLLATE NOCASE IN ({string.Join(',', parameters)}))";
              using var reader = cmd.ExecuteReader(); while (reader.Read()) { if (!reader.IsDBNull(0)) result.Add(Path.GetFullPath(reader.GetString(0))); if (!reader.IsDBNull(1) && reader.GetString(1) != "") result.Add(Path.GetFullPath(reader.GetString(1))); }
        }
        return result;
    }
    public long UpsertLocalTrack(Track t) => AddTrack(t);
    public void Backup(string path)
    {
        var full = Path.GetFullPath(path);
        if (string.Equals(full, DatabasePath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Backup must use a different file.");
        if (File.Exists(full))
            throw new IOException("The backup file already exists.");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using var source = Open();
        using var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = full }.ToString());
        destination.Open();
        source.BackupDatabase(destination);
    }
    public void RecordPlay(long trackId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE tracks SET local_plays=local_plays+1,local_last_played=CASE WHEN julianday(local_last_played) IS NULL OR julianday(local_last_played)<julianday($now) THEN $now ELSE local_last_played END WHERE id=$id";
        cmd.Parameters.AddWithValue("$now", D(DateTime.UtcNow));
        cmd.Parameters.AddWithValue("$id", trackId);
        cmd.ExecuteNonQuery();
    }
    /// <summary>Reduce each selected track's total without changing imported counts.</summary>
    public int ReducePlayCounts(IEnumerable<long> trackIds, long amount)
    {
        if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
        using var c = Open(); using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "UPDATE tracks SET local_plays=local_plays-min($amount,max(0,imported_plays+local_plays)) WHERE id=$id AND imported_plays+local_plays>0";
        cmd.Parameters.AddWithValue("$amount", amount); var id = cmd.Parameters.Add("$id", SqliteType.Integer);
        int changed = 0;
        foreach (var trackId in trackIds.Distinct()) { id.Value = trackId; changed += cmd.ExecuteNonQuery(); }
        tx.Commit(); return changed;
    }
    /// <summary>Add plays to each selected track's total without changing imported counts or last played.</summary>
    public int IncreasePlayCounts(IEnumerable<long> trackIds, long amount)
    {
        if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
        using var c = Open(); using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "UPDATE tracks SET local_plays=local_plays+$amount WHERE id=$id";
        cmd.Parameters.AddWithValue("$amount", amount); var id = cmd.Parameters.Add("$id", SqliteType.Integer);
        int changed = 0;
        foreach (var trackId in trackIds.Distinct()) { id.Value = trackId; changed += cmd.ExecuteNonQuery(); }
        tx.Commit(); return changed;
    }
    public IReadOnlyList<Playlist> GetPlaylists()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT p.*,(SELECT count(*) FROM playlist_items WHERE playlist_id=p.id) AS item_count FROM playlists p ORDER BY p.name COLLATE WBTUNES_NOCASE";
        var list = new List<Playlist>();
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                list.Add(new()
                {
                    Id = N(r, "id"),
                    LibraryId = S(r, "library_id"),
                    PersistentId = S(r, "persistent_id"),
                    Name = S(r, "name"),
                    ParentPersistentId = S(r, "parent_persistent_id"),
                    IsFolder = N(r, "is_folder") != 0,
                    IsSmart = N(r, "is_smart") != 0,
                    IsImported = S(r, "library_id") != "local",
                    Count = N(r, "item_count"),
                    SmartRulesJson = S(r, "smart_rules_json"),
                    RawMetadata = S(r, "raw_metadata")
                });
        // Each count reads the whole library on its own connection, so they run side by side rather than one after another.
        // GetResult rethrows a failed count's own exception, as counting them in turn did.
        Task.WhenAll(list.Where(x => x.SmartRulesJson != "").Select(playlist => Task.Run(() => playlist.Count = CountTracks(new()
        {
            PlaylistId = playlist.Id
        })))).GetAwaiter().GetResult();
        return list;
    }
    public long CreatePlaylist(string name, string? parentPersistentId = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A playlist needs a name.");
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO playlists(library_id,persistent_id,name,parent_persistent_id) VALUES('local',$pid,$name,$parent);SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$pid", Guid.NewGuid().ToString("N"));
        cmd.Parameters.AddWithValue("$name", name.Trim());
        cmd.Parameters.AddWithValue("$parent", parentPersistentId ?? "");
        return (long)cmd.ExecuteScalar()!;
    }
    public long CreateSmartPlaylist(string name, TrackQuery rule)
    {
        rule.PlaylistId = null;
        var id = CreatePlaylist(name);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE playlists SET is_smart=1,smart_rules_json=$json WHERE id=$id";
        cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(rule));
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        RefreshSmartSelection(id);
        return id;
    }
    /// <summary>Picks new songs for a playlist limited by random selection and saves them. Does nothing for any other playlist.</summary>
    public void RefreshSmartSelection(long playlistId)
    {
        using var c = Open(); using var tx = c.BeginTransaction(); using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "SELECT smart_rules_json FROM playlists WHERE id=$id"; cmd.Parameters.AddWithValue("$id", playlistId);
        if (cmd.ExecuteScalar() is not string json || json.Length == 0 || JsonSerializer.Deserialize<TrackQuery>(json) is not { SelectionLimit: { Selection: "random" } limit } rule) return;
        limit.OwnerPlaylistId = playlistId; rule.PlaylistId = null;
        var seed = Random.Shared.NextInt64();
        SaveSelectionSeed(c, tx, playlistId, seed);
        cmd.Parameters.Clear(); cmd.Parameters.AddWithValue("$pick_owner", playlistId); cmd.Parameters.AddWithValue("$pick_seed", seed);
        var where = Filter(rule, cmd);
        cmd.CommandText = $"INSERT INTO smart_limit_picks(playlist_id,track_id,position) SELECT $pick_owner,t.id,row_number() OVER (ORDER BY wbtunes_shuffle(t.id,$pick_seed),t.id) FROM tracks t WHERE {where}";
        cmd.ExecuteNonQuery(); tx.Commit();
    }
    private static void SaveSelectionSeed(SqliteConnection c, SqliteTransaction tx, long playlistId, long seed)
    {
        using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        // A new selection changes the playlist the library XML lists, so it counts as a change for RadioStudio.
        cmd.CommandText = "DELETE FROM smart_limit_picks WHERE playlist_id=$id; INSERT OR REPLACE INTO smart_limit_seeds(playlist_id,seed) VALUES($id,$seed); UPDATE radiostudio_generation SET value=value+1 WHERE id=1";
        cmd.Parameters.AddWithValue("$id", playlistId); cmd.Parameters.AddWithValue("$seed", seed); cmd.ExecuteNonQuery();
    }
    /// <summary>Keeps the songs iTunes had selected when a saved playlist first gets live random-limit rules.</summary>
    private static void StartSelectionFromSavedItems(SqliteConnection c, SqliteTransaction tx, long playlistId)
    {
        SaveSelectionSeed(c, tx, playlistId, Random.Shared.NextInt64());
        using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO smart_limit_picks(playlist_id,track_id,position) SELECT $id,track_id,min(position) FROM playlist_items WHERE playlist_id=$id GROUP BY track_id";
        cmd.Parameters.AddWithValue("$id", playlistId); cmd.ExecuteNonQuery();
    }
    private static void StartImportedSelections(SqliteConnection c, SqliteTransaction tx)
    {
        var started = new List<long>();
        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT id,smart_rules_json FROM playlists p WHERE is_smart=1 AND smart_rules_json LIKE '%\"SelectionLimit\":{%' AND NOT EXISTS (SELECT 1 FROM smart_limit_seeds s WHERE s.playlist_id=p.id)";
            using var r = cmd.ExecuteReader();
            while (r.Read()) if (JsonSerializer.Deserialize<TrackQuery>(r.GetString(1))?.SelectionLimit?.Selection == "random") started.Add(r.GetInt64(0));
        }
        foreach (var id in started) StartSelectionFromSavedItems(c, tx, id);
    }
    public void UpdateSmartPlaylist(long id, string name, TrackQuery rule)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A smart playlist needs a name.", nameof(name));
        rule.PlaylistId = null;
        var json = JsonSerializer.Serialize(rule); string previous;
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT smart_rules_json FROM playlists WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        previous = cmd.ExecuteScalar() as string ?? "";
        cmd.CommandText = "UPDATE playlists SET name=$name,smart_rules_json=$json,locally_edited=1 WHERE id=$id AND is_smart=1";
        cmd.Parameters.AddWithValue("$name", name.Trim()); cmd.Parameters.AddWithValue("$json", json);
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("This playlist does not contain editable WBTunes smart rules.");
        // Renaming keeps the selection. Going live from saved membership starts from those songs; any other rule change picks again.
        if (previous == json) return;
        if (previous.Length > 0 || rule.SelectionLimit?.Selection != "random") { RefreshSmartSelection(id); return; }
        using var tx = c.BeginTransaction(); StartSelectionFromSavedItems(c, tx, id); tx.Commit();
    }
    public long CreateFolder(string name, string? parentPersistentId = null)
    {
        var id = CreatePlaylist(name, parentPersistentId);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE playlists SET is_folder=1 WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
        return id;
    }
    public void RenamePlaylist(long id, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A playlist needs a name.");
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE playlists SET name=$name,locally_edited=1 WHERE id=$id";
        cmd.Parameters.AddWithValue("$name", name.Trim());
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }
    public void MovePlaylistToFolder(long playlistId, long? folderId)
    {
        using var c = Open(); using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "SELECT id,library_id,persistent_id,parent_persistent_id,is_folder FROM playlists";
        var entries = new List<(long Id, string Library, string Persistent, string Parent, bool Folder)>();
        using (var r = cmd.ExecuteReader()) while (r.Read()) entries.Add((r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4) != 0));
        var moving = entries.FirstOrDefault(p => p.Id == playlistId);
        if (moving.Id == 0) throw new ArgumentException("Playlist no longer exists.");
        var target = folderId.HasValue ? entries.FirstOrDefault(p => p.Id == folderId.Value) : default;
        if (folderId.HasValue && (target.Id == 0 || !target.Folder)) throw new InvalidOperationException("Choose a playlist folder.");
        if (folderId.HasValue)
        {
            var matches = entries.Where(p => p.Folder && p.Persistent == target.Persistent && p.Id != moving.Id).ToArray();
            var resolved = matches.FirstOrDefault(p => p.Library == moving.Library);
            if (resolved.Id == 0 && matches.Length == 1) resolved = matches[0];
            if (resolved.Id != target.Id) throw new InvalidOperationException("This folder has an ambiguous imported identity.");
            var seen = new HashSet<long> { moving.Id };
            var parent = target;
            while (parent.Id != 0)
            {
                if (!seen.Add(parent.Id)) throw new InvalidOperationException("A folder cannot be moved inside itself or its descendants.");
                var parents = entries.Where(p => p.Folder && p.Persistent == parent.Parent && p.Id != parent.Id).ToArray();
                var next = parents.FirstOrDefault(p => p.Library == parent.Library);
                parent = next.Id != 0 ? next : parents.Length == 1 ? parents[0] : default;
            }
        }
        cmd.CommandText = "UPDATE playlists SET parent_persistent_id=$parent,locally_edited=1 WHERE id=$id";
        cmd.Parameters.AddWithValue("$parent", folderId.HasValue ? target.Persistent : ""); cmd.Parameters.AddWithValue("$id", playlistId); cmd.ExecuteNonQuery(); tx.Commit();
    }
    /// <summary>Moves the given occurrences next to the target and returns their new positions, in playlist order.</summary>
    public long[] ReorderPlaylistItems(long playlistId, IReadOnlyCollection<long> positions, long targetPosition, bool after)
    {
        if (positions.Count == 0) return Array.Empty<long>();
        using var c = Open(); using var tx = c.BeginTransaction(); using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "SELECT is_folder OR is_smart FROM playlists WHERE id=$p"; cmd.Parameters.AddWithValue("$p", playlistId);
        if (cmd.ExecuteScalar() is not long valid || valid != 0) throw new InvalidOperationException("Choose a regular playlist.");
        cmd.CommandText = "SELECT position,track_id FROM playlist_items WHERE playlist_id=$p ORDER BY position";
        var all = new List<(long Position, long TrackId)>(); using (var reader = cmd.ExecuteReader()) while (reader.Read()) all.Add((reader.GetInt64(0), reader.GetInt64(1)));
        var selected = positions.ToHashSet(); var moved = all.Where(x => selected.Contains(x.Position)).ToList();
        if (moved.Count != selected.Count || !all.Any(x => x.Position == targetPosition)) throw new InvalidOperationException("Playlist order changed; refresh and try again.");
        if (selected.Contains(targetPosition)) { tx.Commit(); return moved.Select(x => x.Position).ToArray(); }
        all.RemoveAll(x => selected.Contains(x.Position));
        var insertion = all.FindIndex(x => x.Position == targetPosition) + (after ? 1 : 0);
        all.InsertRange(insertion, moved);
        cmd.CommandText = "DELETE FROM playlist_items WHERE playlist_id=$p"; cmd.ExecuteNonQuery();
        cmd.CommandText = "INSERT INTO playlist_items(playlist_id,position,track_id) VALUES($p,$position,$track)";
        cmd.Parameters.AddWithValue("$position", 0L); cmd.Parameters.AddWithValue("$track", 0L); cmd.Prepare();
        for (var index = 0; index < all.Count; index++) { cmd.Parameters["$position"].Value = index; cmd.Parameters["$track"].Value = all[index].TrackId; cmd.ExecuteNonQuery(); }
        cmd.Parameters.Clear(); cmd.CommandText = "UPDATE playlists SET locally_edited=1 WHERE id=$p"; cmd.Parameters.AddWithValue("$p", playlistId); cmd.ExecuteNonQuery(); tx.Commit();
        return Enumerable.Range(insertion, moved.Count).Select(index => (long)index).ToArray();
    }
    public void AddToPlaylist(long playlistId, IEnumerable<long> trackIds)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT is_folder OR is_smart FROM playlists WHERE id=$p";
        cmd.Parameters.AddWithValue("$p", playlistId);
        if (cmd.ExecuteScalar() is not long valid || valid != 0)
            throw new InvalidOperationException("Choose a regular playlist.");
        cmd.CommandText = "SELECT coalesce(max(position),-1)+1 FROM playlist_items WHERE playlist_id=$p";
        var position = (long)cmd.ExecuteScalar()!;
        cmd.CommandText = "INSERT INTO playlist_items VALUES($p,$position,$track)";
        cmd.Parameters.AddWithValue("$position", 0L);
        cmd.Parameters.AddWithValue("$track", 0L);
        foreach (var id in trackIds)
        {
            cmd.Parameters["$position"].Value = position++;
            cmd.Parameters["$track"].Value = id;
            cmd.ExecuteNonQuery();
        }
        cmd.Parameters.Clear();
        cmd.CommandText = "UPDATE playlists SET locally_edited=1 WHERE id=$p";
        cmd.Parameters.AddWithValue("$p", playlistId);
        cmd.ExecuteNonQuery();
        tx.Commit();
    }
    public (int Added, int Skipped) AddNewTracksToPlaylist(long playlistId, IEnumerable<long> trackIds)
    {
        using var c = Open(); using var tx = c.BeginTransaction(); using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "SELECT is_folder OR is_smart FROM playlists WHERE id=$p"; cmd.Parameters.AddWithValue("$p", playlistId);
        if (cmd.ExecuteScalar() is not long valid || valid != 0) throw new InvalidOperationException("Choose a regular playlist.");
        cmd.CommandText = "SELECT track_id, position FROM playlist_items WHERE playlist_id=$p";
        var existing = new HashSet<long>(); long position = 0;
        using (var reader = cmd.ExecuteReader()) while (reader.Read()) { existing.Add(reader.GetInt64(0)); position = Math.Max(position, reader.GetInt64(1) + 1); }
        cmd.CommandText = "INSERT INTO playlist_items(playlist_id,position,track_id) VALUES($p,$position,$track)";
        cmd.Parameters.AddWithValue("$position", 0L); cmd.Parameters.AddWithValue("$track", 0L);
        int added = 0, skipped = 0;
        foreach (var id in trackIds)
        {
            if (!existing.Add(id)) { skipped++; continue; }
            cmd.Parameters["$position"].Value = position++; cmd.Parameters["$track"].Value = id; cmd.ExecuteNonQuery(); added++;
        }
        if (added > 0) { cmd.CommandText = "UPDATE playlists SET locally_edited=1 WHERE id=$p"; cmd.ExecuteNonQuery(); }
        tx.Commit(); return (added, skipped);
    }
    /// <summary>Appends tracks and, for a cut, removes the verified source occurrences in one transaction.</summary>
    public void PastePlaylistTracks(long targetId, IReadOnlyList<long> trackIds, long? sourceId = null, IReadOnlyList<long>? sourcePositions = null)
    {
        if (trackIds.Count == 0) return;
        if (sourceId.HasValue && (sourcePositions == null || sourcePositions.Count != trackIds.Count || sourcePositions.Distinct().Count() != sourcePositions.Count))
            throw new InvalidOperationException("The cut selection is invalid.");
        using var c = Open(); using var tx = c.BeginTransaction(); using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "SELECT is_folder OR is_smart FROM playlists WHERE id=$p"; cmd.Parameters.AddWithValue("$p", targetId);
        if (cmd.ExecuteScalar() is not long valid || valid != 0) throw new InvalidOperationException("Choose a regular playlist.");
        if (sourceId.HasValue)
        {
            cmd.Parameters["$p"].Value = sourceId.Value;
            if (cmd.ExecuteScalar() is not long sourceValid || sourceValid != 0) throw new InvalidOperationException("The source playlist is no longer available.");
            cmd.CommandText = "SELECT track_id FROM playlist_items WHERE playlist_id=$p AND position=$position";
            cmd.Parameters.AddWithValue("$position", 0L);
            for (var i = 0; i < trackIds.Count; i++)
            {
                cmd.Parameters["$position"].Value = sourcePositions![i];
                if (cmd.ExecuteScalar() is not long actual || actual != trackIds[i]) throw new InvalidOperationException("The source playlist changed after cutting. Cut the tracks again.");
            }
            cmd.CommandText = "DELETE FROM playlist_items WHERE playlist_id=$p AND position=$position";
            foreach (var position in sourcePositions!) { cmd.Parameters["$position"].Value = position; cmd.ExecuteNonQuery(); }
            RenumberPlaylist(cmd, sourceId.Value);
        }
        cmd.Parameters.Clear(); cmd.Parameters.AddWithValue("$p", targetId);
        cmd.CommandText = "SELECT coalesce(max(position),-1)+1 FROM playlist_items WHERE playlist_id=$p";
        var next = (long)cmd.ExecuteScalar()!;
        cmd.CommandText = "INSERT INTO playlist_items(playlist_id,position,track_id) VALUES($p,$position,$track)";
        cmd.Parameters.AddWithValue("$position", 0L); cmd.Parameters.AddWithValue("$track", 0L);
        foreach (var trackId in trackIds) { cmd.Parameters["$position"].Value = next++; cmd.Parameters["$track"].Value = trackId; cmd.ExecuteNonQuery(); }
        cmd.Parameters.Clear(); cmd.Parameters.AddWithValue("$p", targetId);
        cmd.CommandText = "UPDATE playlists SET locally_edited=1 WHERE id=$p"; cmd.ExecuteNonQuery();
        tx.Commit();
    }
    public (int Added, int Skipped) MoveNewTracksToPlaylist(long targetId, IReadOnlyList<long> trackIds, long sourceId, IReadOnlyList<long> sourcePositions)
    {
        if (sourcePositions.Count != trackIds.Count || sourcePositions.Distinct().Count() != sourcePositions.Count) throw new InvalidOperationException("The cut selection is invalid.");
        using var c = Open(); using var tx = c.BeginTransaction(); using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "SELECT is_folder OR is_smart FROM playlists WHERE id=$p"; cmd.Parameters.AddWithValue("$p", targetId);
        if (cmd.ExecuteScalar() is not long valid || valid != 0) throw new InvalidOperationException("Choose a regular playlist.");
        cmd.Parameters["$p"].Value = sourceId;
        if (cmd.ExecuteScalar() is not long sourceValid || sourceValid != 0) throw new InvalidOperationException("The source playlist is no longer available.");
        cmd.CommandText = "SELECT track_id FROM playlist_items WHERE playlist_id=$p AND position=$position"; cmd.Parameters.AddWithValue("$position", 0L);
        for (var i = 0; i < trackIds.Count; i++) { cmd.Parameters["$position"].Value = sourcePositions[i]; if (cmd.ExecuteScalar() is not long actual || actual != trackIds[i]) throw new InvalidOperationException("The source playlist changed after cutting. Cut the tracks again."); }
        cmd.Parameters["$p"].Value = targetId; cmd.CommandText = "SELECT track_id, position FROM playlist_items WHERE playlist_id=$p";
        var existing = new HashSet<long>(); long next = 0;
        using (var reader = cmd.ExecuteReader()) while (reader.Read()) { existing.Add(reader.GetInt64(0)); next = Math.Max(next, reader.GetInt64(1) + 1); }
        var moves = new List<(long Track, long Position)>();
        for (var i = 0; i < trackIds.Count; i++) if (existing.Add(trackIds[i])) moves.Add((trackIds[i], sourcePositions[i]));
        cmd.Parameters["$p"].Value = sourceId; cmd.CommandText = "DELETE FROM playlist_items WHERE playlist_id=$p AND position=$position";
        foreach (var move in moves) { cmd.Parameters["$position"].Value = move.Position; cmd.ExecuteNonQuery(); }
        if (moves.Count > 0) RenumberPlaylist(cmd, sourceId);
        cmd.Parameters.Clear(); cmd.Parameters.AddWithValue("$p", targetId); cmd.Parameters.AddWithValue("$position", 0L); cmd.Parameters.AddWithValue("$track", 0L);
        cmd.CommandText = "INSERT INTO playlist_items(playlist_id,position,track_id) VALUES($p,$position,$track)";
        foreach (var move in moves) { cmd.Parameters["$position"].Value = next++; cmd.Parameters["$track"].Value = move.Track; cmd.ExecuteNonQuery(); }
        if (moves.Count > 0) { cmd.CommandText = "UPDATE playlists SET locally_edited=1 WHERE id=$p"; cmd.ExecuteNonQuery(); }
        tx.Commit(); return (moves.Count, trackIds.Count - moves.Count);
    }
    public void RemoveFromPlaylist(long playlistId, IEnumerable<long> trackIds)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM playlist_items WHERE playlist_id=$p AND track_id=$t";
        cmd.Parameters.AddWithValue("$p", playlistId);
        cmd.Parameters.AddWithValue("$t", 0L);
        foreach (var id in trackIds)
        {
            cmd.Parameters["$t"].Value = id;
            cmd.ExecuteNonQuery();
        }
        RenumberPlaylist(cmd, playlistId);
        tx.Commit();
    }
    public void RemovePlaylistPositions(long playlistId, IEnumerable<long> positions)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT is_folder OR is_smart FROM playlists WHERE id=$p";
        cmd.Parameters.AddWithValue("$p", playlistId);
        if (cmd.ExecuteScalar() is not long valid || valid != 0)
            throw new InvalidOperationException("Choose a regular playlist.");
        cmd.CommandText = "DELETE FROM playlist_items WHERE playlist_id=$p AND position=$position";
        cmd.Parameters.AddWithValue("$position", 0L);
        foreach (var position in positions)
        {
            cmd.Parameters["$position"].Value = position;
            cmd.ExecuteNonQuery();
        }
        RenumberPlaylist(cmd, playlistId);
        tx.Commit();
    }
    private static void RenumberPlaylist(SqliteCommand cmd, long playlistId)
    {
        cmd.Parameters.Clear();
        cmd.Parameters.AddWithValue("$p", playlistId);
        cmd.CommandText = """
        CREATE TEMP TABLE playlist_renumber AS SELECT position, row_number() OVER (ORDER BY position)-1 AS new_position FROM playlist_items WHERE playlist_id=$p;
        UPDATE playlist_items SET position=-position-1 WHERE playlist_id=$p;
        UPDATE playlist_items SET position=(SELECT new_position FROM playlist_renumber WHERE position=-playlist_items.position-1) WHERE playlist_id=$p;
        DROP TABLE playlist_renumber;
        UPDATE playlists SET locally_edited=1 WHERE id=$p;
        """;
        cmd.ExecuteNonQuery();
    }
    /// <summary>Swaps the occurrence with its neighbor and returns the occurrence's new position.</summary>
    public long MovePlaylistItem(long playlistId, long position, int delta)
    {
        if (delta == 0)
            return position;
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT is_folder OR is_smart FROM playlists WHERE id=$p";
        cmd.Parameters.AddWithValue("$p", playlistId);
        if (cmd.ExecuteScalar() is not long valid || valid != 0)
            throw new InvalidOperationException("Choose a regular playlist.");
        cmd.Parameters.AddWithValue("$position", position);
        cmd.CommandText = "SELECT count(*) FROM playlist_items WHERE playlist_id=$p AND position=$position";
        if ((long)cmd.ExecuteScalar()! == 0)
            throw new ArgumentException("The selected playlist occurrence no longer exists.");
        cmd.CommandText = $"SELECT position FROM playlist_items WHERE playlist_id=$p AND position {(delta < 0 ? "<" : ">")} $position ORDER BY position {(delta < 0 ? "DESC" : "ASC")} LIMIT 1";
        if (cmd.ExecuteScalar() is not long neighbor)
        {
            tx.Commit();
            return position;
        }
        cmd.Parameters.AddWithValue("$neighbor", neighbor);
        cmd.CommandText = """
        UPDATE playlist_items SET position=-1 WHERE playlist_id=$p AND position=$position;
        UPDATE playlist_items SET position=$position WHERE playlist_id=$p AND position=$neighbor;
        UPDATE playlist_items SET position=$neighbor WHERE playlist_id=$p AND position=-1;
        UPDATE playlists SET locally_edited=1 WHERE id=$p;
        """;
        cmd.ExecuteNonQuery();
        tx.Commit();
        return neighbor;
    }
    public void DeletePlaylist(long playlistId)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = "SELECT library_id,persistent_id FROM playlists WHERE id=$id"; cmd.Parameters.AddWithValue("$id", playlistId);
        string libraryId; string persistentId;
        using (var reader = cmd.ExecuteReader()) { if (!reader.Read()) { tx.Rollback(); return; } libraryId = reader.GetString(0); persistentId = reader.GetString(1); }
        if (libraryId != "local")
        {
            cmd.Parameters.Clear(); cmd.CommandText = "INSERT INTO deleted_playlists(library_id,persistent_id) VALUES($library,$persistent) ON CONFLICT DO NOTHING";
            cmd.Parameters.AddWithValue("$library", libraryId); cmd.Parameters.AddWithValue("$persistent", persistentId); cmd.ExecuteNonQuery();
        }
        cmd.Parameters.Clear(); cmd.CommandText = "DELETE FROM playlists WHERE id=$id"; cmd.Parameters.AddWithValue("$id", playlistId); cmd.ExecuteNonQuery();
        tx.Commit();
    }
}
