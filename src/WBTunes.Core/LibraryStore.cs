using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text.Json;

namespace WBTunes.Core;

/// <summary>Each operation opens its own connection. Writers are atomic; readers use WAL snapshots.</summary>
public sealed partial class LibraryStore
{
    private readonly string connectionString;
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
        ["TrackNumber"] = "track_number",
        ["DiscNumber"] = "disc_number",
        ["Year"] = "year",
        ["Rating"] = "rating",
        ["PlayCount"] = "(t.imported_plays+t.local_plays)",
        ["DurationMs"] = "duration_ms",
        ["Location"] = "location",
        ["Kind"] = "kind",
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
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS tracks(
              id INTEGER PRIMARY KEY, library_id TEXT NOT NULL, persistent_id TEXT NOT NULL,
              title TEXT NOT NULL DEFAULT '',artist TEXT NOT NULL DEFAULT '',album_artist TEXT NOT NULL DEFAULT '',album TEXT NOT NULL DEFAULT '',
              genre TEXT NOT NULL DEFAULT '',composer TEXT NOT NULL DEFAULT '',grouping_name TEXT NOT NULL DEFAULT '',
              sort_title TEXT NOT NULL DEFAULT '',sort_artist TEXT NOT NULL DEFAULT '',sort_album TEXT NOT NULL DEFAULT '',
              sort_album_artist TEXT NOT NULL DEFAULT '',sort_composer TEXT NOT NULL DEFAULT '',
              track_number INTEGER NOT NULL DEFAULT 0,disc_number INTEGER NOT NULL DEFAULT 0,year INTEGER NOT NULL DEFAULT 0,rating INTEGER NOT NULL DEFAULT 0,
              imported_plays INTEGER NOT NULL DEFAULT 0,local_plays INTEGER NOT NULL DEFAULT 0,skip_count INTEGER NOT NULL DEFAULT 0,
              duration_ms INTEGER NOT NULL DEFAULT 0,location TEXT NOT NULL DEFAULT '',kind TEXT NOT NULL DEFAULT '',comments TEXT NOT NULL DEFAULT '',
              date_added TEXT,last_played TEXT,local_last_played TEXT,compilation INTEGER NOT NULL DEFAULT 0,enabled INTEGER NOT NULL DEFAULT 1,
              locally_edited INTEGER NOT NULL DEFAULT 0,raw_metadata TEXT NOT NULL DEFAULT '{}',UNIQUE(library_id,persistent_id));
            CREATE INDEX IF NOT EXISTS tracks_artist ON tracks(artist COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS tracks_album_artist ON tracks(album_artist COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS tracks_album ON tracks(album COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS tracks_genre ON tracks(genre COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS tracks_grouping ON tracks(grouping_name COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS tracks_title ON tracks(title COLLATE NOCASE);
            CREATE TABLE IF NOT EXISTS playlists(id INTEGER PRIMARY KEY,library_id TEXT NOT NULL,persistent_id TEXT NOT NULL,name TEXT NOT NULL,
              parent_persistent_id TEXT NOT NULL DEFAULT '',is_folder INTEGER NOT NULL DEFAULT 0,is_smart INTEGER NOT NULL DEFAULT 0,
              smart_rules_json TEXT NOT NULL DEFAULT '',raw_metadata TEXT NOT NULL DEFAULT '{}',locally_edited INTEGER NOT NULL DEFAULT 0,
              UNIQUE(library_id,persistent_id));
            CREATE TABLE IF NOT EXISTS playlist_items(playlist_id INTEGER NOT NULL REFERENCES playlists(id) ON DELETE CASCADE,
              position INTEGER NOT NULL,track_id INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,PRIMARY KEY(playlist_id,position));
            CREATE INDEX IF NOT EXISTS playlist_track ON playlist_items(track_id);
            CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY,value TEXT NOT NULL);
            """;
        cmd.ExecuteNonQuery();
        MigrateTrackSorting(c);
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
            cmd.CommandText = $"UPDATE tracks SET {column}=coalesce(CAST(json_extract(raw_metadata,$key) AS TEXT),'') WHERE json_valid(raw_metadata)";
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
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=60000;";
        cmd.ExecuteNonQuery();
        return c;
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
    private static Track ReadTrack(SqliteDataReader r) => new()
    {
        Id = N(r, "id"),
        PersistentId = S(r, "persistent_id"),
        Title = S(r, "title"),
        Artist = S(r, "artist"),
        AlbumArtist = S(r, "album_artist"),
        Album = S(r, "album"),
        Genre = S(r, "genre"),
        Composer = S(r, "composer"),
        Grouping = S(r, "grouping_name"),
        SortTitle = S(r, "sort_title"),
        SortArtist = S(r, "sort_artist"),
        SortAlbum = S(r, "sort_album"),
        SortAlbumArtist = S(r, "sort_album_artist"),
        SortComposer = S(r, "sort_composer"),
        TrackNumber = (int)N(r, "track_number"),
        DiscNumber = (int)N(r, "disc_number"),
        Year = (int)N(r, "year"),
        Rating = (int)N(r, "rating"),
        PlayCount = N(r, "imported_plays") + N(r, "local_plays"),
        SkipCount = N(r, "skip_count"),
        DurationMs = N(r, "duration_ms"),
        Location = S(r, "location"),
        Kind = S(r, "kind"),
        Comments = S(r, "comments"),
        DateAdded = ParseDate(S(r, "date_added")),
        LastPlayed = ParseDate(string.CompareOrdinal(S(r, "last_played"), S(r, "local_last_played")) >= 0 ? S(r, "last_played") : S(r, "local_last_played")),
        Compilation = N(r, "compilation") != 0,
        Enabled = N(r, "enabled") != 0
    };
    private static string Filter(TrackQuery q, SqliteCommand cmd, string prefix = "")
    {
        var clauses = new List<string> { "1=1" };
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            clauses.Add($"(t.title LIKE ${prefix}search ESCAPE '\\' OR t.artist LIKE ${prefix}search ESCAPE '\\' OR t.album LIKE ${prefix}search ESCAPE '\\' OR t.album_artist LIKE ${prefix}search ESCAPE '\\' OR t.composer LIKE ${prefix}search ESCAPE '\\' OR t.grouping_name LIKE ${prefix}search ESCAPE '\\' OR t.comments LIKE ${prefix}search ESCAPE '\\')");
            cmd.Parameters.AddWithValue("$" + prefix + "search", "%" + q.Search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%");
        }
        foreach (var (name, value) in new[] { ("artist", q.Artist), ("album_artist", q.AlbumArtist), ("album", q.Album), ("genre", q.Genre), ("composer", q.Composer), ("grouping_name", q.Grouping) })
            if (value != null)
            {
                clauses.Add($"t.{name}=${prefix}{name} COLLATE NOCASE");
                cmd.Parameters.AddWithValue("$" + prefix + name, value);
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
        if (q.MaximumPlayCount.HasValue)
        {
            clauses.Add($"t.imported_plays+t.local_plays <= ${prefix}plays");
            cmd.Parameters.AddWithValue("$" + prefix + "plays", q.MaximumPlayCount.Value);
        }
        if (q.RequiredRule != null)
            clauses.Add("(" + Filter(q.RequiredRule, cmd, prefix + "smart_") + ")");
        return string.Join(" AND ", clauses);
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
        var query = JsonSerializer.Deserialize<TrackQuery>(JsonSerializer.Serialize(source))!;
        query.PlaylistId = null;
        query.RequiredRule = rule;
        return query;
    }
    private static string SortExpression(TrackQuery q)
    {
        var terms = q.Sorts is { Count: > 0 } ? q.Sorts : new List<SortTerm> { new(q.SortBy, q.Desc) };
        var expressions = new List<string>();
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
            expressions.Add($"{sort} COLLATE NOCASE {(term.Desc ? "DESC" : "ASC")}");
        }
        expressions.Add("t.disc_number,t.track_number,t.id");
        if (q.PlaylistId.HasValue)
            expressions.Add("pi.position");
        return string.Join(",", expressions);
    }
    public IReadOnlyList<Track> QueryTracks(TrackQuery query)
    {
        using var c = Open();
        var q = ExpandSmart(query, c);
        using var cmd = c.CreateCommand();
        var where = Filter(q, cmd);
        cmd.CommandText = $"SELECT t.*,{(q.PlaylistId.HasValue ? "pi.position" : "NULL")} AS playlist_position FROM tracks t {(q.PlaylistId.HasValue ? Join : "")} WHERE {where} ORDER BY {SortExpression(q)} LIMIT $limit OFFSET $offset";
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(q.Limit, 1, 1000000));
        cmd.Parameters.AddWithValue("$offset", Math.Max(0, q.Offset));
        using var r = cmd.ExecuteReader();
        var result = new List<Track>();
        while (r.Read())
        {
            var track = ReadTrack(r);
            track.PlaylistPosition = r["playlist_position"] is DBNull ? null : r.GetInt64(r.GetOrdinal("playlist_position"));
            result.Add(track);
        }
        return result;
    }
    /// <summary>Builds a lightweight playback queue for the entire matching view, independent of page offset/size.</summary>
    public IReadOnlyList<QueueEntry> QueryQueue(TrackQuery query)
    {
        using var c = Open();
        var q = ExpandSmart(query, c);
        using var cmd = c.CreateCommand();
        var where = Filter(q, cmd);
        cmd.CommandText = $"SELECT t.id,{(q.PlaylistId.HasValue ? "pi.position" : "NULL")} AS playlist_position FROM tracks t {(q.PlaylistId.HasValue ? Join : "")} WHERE {where} ORDER BY {SortExpression(q)} LIMIT 1000000";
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
        cmd.CommandText = "SELECT t.* FROM tracks t WHERE t.id=$id";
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
    public IReadOnlyList<string> GetFacets(string field, TrackQuery? query = null)
    {
        if (!Fields.TryGetValue(field, out var col) || !new[] { "artist", "album", "genre", "composer", "grouping_name", "album_artist" }.Contains(col))
            throw new ArgumentException("Unsupported browser field", nameof(field));
        using var c = Open();
        var q = ExpandSmart(query ?? new(), c);
        using var cmd = c.CreateCommand();
        var where = Filter(q, cmd);
        cmd.CommandText = $"SELECT DISTINCT t.{col} FROM tracks t {(q.PlaylistId.HasValue ? Join : "")} WHERE {where} ORDER BY t.{col} COLLATE NOCASE";
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read())
            list.Add(r.GetString(0));
        return list;
    }
    public void SaveTrack(Track t)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
        UPDATE tracks SET title=$title,artist=$artist,album_artist=$albumArtist,album=$album,genre=$genre,composer=$composer,
        grouping_name=$grouping,sort_title=$sortTitle,sort_artist=$sortArtist,sort_album=$sortAlbum,sort_album_artist=$sortAlbumArtist,sort_composer=$sortComposer,track_number=$track,disc_number=$disc,
        year=$year,rating=$rating,location=$location,comments=$comments,compilation=$compilation,enabled=$enabled,locally_edited=1 WHERE id=$id
        """;
        TrackParameters(cmd, t);
        cmd.Parameters.AddWithValue("$id", t.Id);
        cmd.ExecuteNonQuery();
    }
    private static void TrackParameters(SqliteCommand cmd, Track t)
    {
        foreach (var (name, value) in new (string, object)[] { ("title", t.Title), ("artist", t.Artist), ("albumArtist", t.AlbumArtist), ("album", t.Album), ("genre", t.Genre), ("composer", t.Composer), ("grouping", t.Grouping), ("sortTitle", t.SortTitle), ("sortArtist", t.SortArtist), ("sortAlbum", t.SortAlbum), ("sortAlbumArtist", t.SortAlbumArtist), ("sortComposer", t.SortComposer), ("track", t.TrackNumber), ("disc", t.DiscNumber), ("year", t.Year), ("rating", Math.Clamp(t.Rating, 0, 100)), ("location", t.Location), ("comments", t.Comments), ("compilation", t.Compilation ? 1 : 0), ("enabled", t.Enabled ? 1 : 0) })
            cmd.Parameters.AddWithValue("$" + name, value ?? "");
    }
    public long AddTrack(Track t)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        // A local file is imported only once; converted files have a different path.
        cmd.CommandText = "SELECT id FROM tracks WHERE location=$p COLLATE NOCASE LIMIT 1";
        cmd.Parameters.AddWithValue("$p", Path.GetFullPath(t.Location));
        if (cmd.ExecuteScalar() is long existing)
            return existing;
        cmd.Parameters.Clear();
        cmd.CommandText = """
        INSERT INTO tracks(library_id,persistent_id,title,artist,album_artist,album,genre,composer,grouping_name,sort_title,sort_artist,sort_album,sort_album_artist,sort_composer,
        track_number,disc_number,year,rating,location,comments,compilation,enabled,duration_ms,kind,date_added,imported_plays,locally_edited)
        VALUES('local',$pid,$title,$artist,$albumArtist,$album,$genre,$composer,$grouping,$sortTitle,$sortArtist,$sortAlbum,$sortAlbumArtist,$sortComposer,$track,$disc,$year,$rating,
        $location,$comments,$compilation,$enabled,$duration,$kind,$added,$plays,1);SELECT last_insert_rowid();
        """;
        t.Location = Path.GetFullPath(t.Location);
        TrackParameters(cmd, t);
        cmd.Parameters.AddWithValue("$pid", string.IsNullOrEmpty(t.PersistentId) ? Guid.NewGuid().ToString("N") : t.PersistentId);
        cmd.Parameters.AddWithValue("$duration", t.DurationMs);
        cmd.Parameters.AddWithValue("$kind", t.Kind);
        cmd.Parameters.AddWithValue("$added", D(t.DateAdded ?? DateTime.UtcNow));
        cmd.Parameters.AddWithValue("$plays", t.PlayCount);
        return (long)cmd.ExecuteScalar()!;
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
        cmd.CommandText = "UPDATE tracks SET local_plays=local_plays+1,local_last_played=$now WHERE id=$id";
        cmd.Parameters.AddWithValue("$now", D(DateTime.UtcNow));
        cmd.Parameters.AddWithValue("$id", trackId);
        cmd.ExecuteNonQuery();
    }
    public IReadOnlyList<Playlist> GetPlaylists()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT p.*,(SELECT count(*) FROM playlist_items WHERE playlist_id=p.id) AS item_count FROM playlists p ORDER BY p.name COLLATE NOCASE";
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
                    SmartRulesJson = S(r, "smart_rules_json")
                });
        foreach (var playlist in list.Where(x => x.SmartRulesJson != ""))
            playlist.Count = CountTracks(new()
            {
                PlaylistId = playlist.Id
            });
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
        return id;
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
        cmd.Parameters.Clear();
        cmd.CommandText = "UPDATE playlists SET locally_edited=1 WHERE id=$p";
        cmd.Parameters.AddWithValue("$p", playlistId);
        cmd.ExecuteNonQuery();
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
        cmd.Parameters.Clear();
        cmd.CommandText = "UPDATE playlists SET locally_edited=1 WHERE id=$p";
        cmd.Parameters.AddWithValue("$p", playlistId);
        cmd.ExecuteNonQuery();
        tx.Commit();
    }
    public void MovePlaylistItem(long playlistId, long position, int delta)
    {
        if (delta == 0)
            return;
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
            return;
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
    }
    public void DeletePlaylist(long playlistId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM playlists WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", playlistId);
        cmd.ExecuteNonQuery();
    }
}
