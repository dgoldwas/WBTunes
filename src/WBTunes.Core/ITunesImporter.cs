using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text.Json;
using System.Xml;

namespace WBTunes.Core;

public sealed partial class LibraryStore
{
    public ImportResult ImportXml(string path, IProgress<ImportProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var logDirectory = Path.Combine(Path.GetDirectoryName(DatabasePath)!, "Import Logs");
        Directory.CreateDirectory(logDirectory);
        var logPath = Path.Combine(logDirectory, $"import-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}.log");
        using var log = new StreamWriter(logPath, false, System.Text.Encoding.UTF8) { AutoFlush = true };
        log.WriteLine($"Source: {Path.GetFullPath(path)}");
        log.WriteLine($"Started UTC: {DateTime.UtcNow:O}");
        try
        {
            return ImportXmlCore(path, progress, cancellationToken, log, logPath);
        }
        catch (OperationCanceledException)
        {
            log.WriteLine("Import canceled; database changes rolled back.");
            throw;
        }
        catch (Exception ex)
        {
            log.WriteLine($"Import failed; database changes rolled back: {ex}");
            ex.Data["ImportLogPath"] = logPath;
            throw;
        }
    }
    private ImportResult ImportXmlCore(string path, IProgress<ImportProgress>? progress, CancellationToken cancellationToken, TextWriter log, string logPath)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, FileOptions.SequentialScan);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreWhitespace = true, IgnoreComments = true, MaxCharactersFromEntities = 1024 });
        reader.MoveToContent();
        if (reader.Name != "plist")
            throw new InvalidDataException("Choose an exported iTunes XML property-list library.");
        reader.ReadStartElement("plist");
        reader.MoveToContent();
        if (reader.Name != "dict")
            throw new InvalidDataException("The library has no root dictionary.");
        reader.ReadStartElement("dict");
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var init = c.CreateCommand();
        init.Transaction = tx;
        init.CommandText = "DROP TABLE IF EXISTS temp.import_track_map; CREATE TEMP TABLE import_track_map(source_id TEXT PRIMARY KEY,track_id INTEGER NOT NULL);";
        init.ExecuteNonQuery();
        var root = new Dictionary<string, object?>();
        var libraryId = "";
        long tracks = 0, skipped = 0, playlists = 0;
        var lastProgress = Environment.TickCount64;
        bool foundTracks = false;
        using var upsert = BuildTrackUpsert(c, tx);
        using var metadataCommand = c.CreateCommand();
        metadataCommand.Transaction = tx;
        metadataCommand.CommandText = UpsertRawMetadata;
        metadataCommand.Parameters.Add("$id", SqliteType.Integer);
        metadataCommand.Parameters.Add("$raw", SqliteType.Text);
        long ImportTrack(Track track, Dictionary<string, object?> metadata)
        {
            SetTrackUpsert(upsert, track, libraryId, metadata);
            var id = (long)upsert.ExecuteScalar()!;
            metadataCommand.Parameters["$id"].Value = id;
            metadataCommand.Parameters["$raw"].Value = upsert.Parameters["$raw"].Value;
            metadataCommand.ExecuteNonQuery();
            return id;
        }
        using var map = c.CreateCommand();
        map.Transaction = tx;
        map.CommandText = "INSERT OR REPLACE INTO import_track_map(source_id,track_id) VALUES($source,$id)";
        map.Parameters.AddWithValue("$source", "");
        map.Parameters.AddWithValue("$id", 0L);
        map.Prepare();
        using var findExisting = c.CreateCommand();
        findExisting.Transaction = tx;
        findExisting.CommandText = """
            SELECT id FROM tracks WHERE library_id=$lib AND persistent_id=$pid
            UNION ALL SELECT track_id FROM import_track_aliases WHERE library_id=$lib AND persistent_id=$pid
            UNION ALL SELECT id FROM tracks WHERE $location<>'' AND (location=$location COLLATE NOCASE OR (source_location<>'' AND source_location=$location COLLATE NOCASE))
            LIMIT 1
            """;
        findExisting.Parameters.AddWithValue("$lib", ""); findExisting.Parameters.AddWithValue("$pid", ""); findExisting.Parameters.AddWithValue("$location", "");
        findExisting.Prepare();
        using var tombstone = c.CreateCommand(); tombstone.Transaction = tx;
        tombstone.CommandText = "SELECT 1 FROM deleted_tracks WHERE library_id=$lib AND persistent_id=$pid";
        tombstone.Parameters.AddWithValue("$lib", ""); tombstone.Parameters.AddWithValue("$pid", ""); tombstone.Prepare();
        using var owner = c.CreateCommand(); owner.Transaction = tx;
        owner.CommandText = "SELECT 1 FROM tracks WHERE id=$id AND library_id=$lib AND persistent_id=$pid";
        owner.Parameters.AddWithValue("$id", 0L); owner.Parameters.AddWithValue("$lib", ""); owner.Parameters.AddWithValue("$pid", ""); owner.Prepare();
        using var alias = c.CreateCommand(); alias.Transaction = tx;
        alias.CommandText = "INSERT INTO import_track_aliases(library_id,persistent_id,track_id) VALUES($lib,$pid,$id) ON CONFLICT(library_id,persistent_id) DO UPDATE SET track_id=excluded.track_id";
        alias.Parameters.AddWithValue("$lib", ""); alias.Parameters.AddWithValue("$pid", ""); alias.Parameters.AddWithValue("$id", 0L); alias.Prepare();
        while (reader.MoveToContent() == XmlNodeType.Element)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = reader.ReadElementContentAsString("key", "");
            reader.MoveToContent();
            if (key == "Tracks")
            {
                if (string.IsNullOrWhiteSpace(libraryId))
                    throw new InvalidDataException("Library Persistent ID must precede Tracks in the iTunes export.");
                if (foundTracks)
                    throw new InvalidDataException("Duplicate Tracks dictionary.");
                foundTracks = true;
                var empty = reader.IsEmptyElement;
                reader.ReadStartElement("dict");
                if (!empty)
                {
                    while (reader.MoveToContent() == XmlNodeType.Element)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var source = reader.ReadElementContentAsString("key", "");
                        reader.MoveToContent();
                        var metadata = ReadValue(reader) as Dictionary<string, object?> ?? throw new InvalidDataException("Invalid track dictionary.");
                        if (progress != null && Environment.TickCount64 - lastProgress >= 250)
                        {
                            progress.Report(new(tracks, playlists, $"Reading XML · {tracks:N0} audio tracks", stream.Position, stream.Length));
                            lastProgress = Environment.TickCount64;
                        }
                        if (!IsAudio(metadata))
                        {
                            skipped++;
                            log.WriteLine($"Skipped non-audio track {source}: {Text(metadata, "Name")} ({Text(metadata, "Kind")})");
                            continue;
                        }
                        var track = FromMetadata(metadata);
                        if (string.IsNullOrEmpty(track.PersistentId))
                            track.PersistentId = "source:" + source;
                        tombstone.Parameters["$lib"].Value = libraryId; tombstone.Parameters["$pid"].Value = track.PersistentId;
                        if (tombstone.ExecuteScalar() != null) { skipped++; log.WriteLine($"Skipped previously removed track {source}: {track.Title}"); continue; }
                        findExisting.Parameters["$lib"].Value = libraryId; findExisting.Parameters["$pid"].Value = track.PersistentId; findExisting.Parameters["$location"].Value = track.Location;
                        var existing = findExisting.ExecuteScalar();
                        long id;
                        if (existing is long existingId)
                        {
                            id = existingId;
                            // Only the owning import may refresh metadata; aliases must not overwrite local or other-library edits.
                            owner.Parameters["$id"].Value = id; owner.Parameters["$lib"].Value = libraryId; owner.Parameters["$pid"].Value = track.PersistentId;
                            if (owner.ExecuteScalar() != null) id = ImportTrack(track, metadata);
                            else log.WriteLine($"Matched existing track for source {source}: {track.Title} ({track.Location})");
                        }
                        else id = ImportTrack(track, metadata);
                        alias.Parameters["$lib"].Value = libraryId; alias.Parameters["$pid"].Value = track.PersistentId; alias.Parameters["$id"].Value = id; alias.ExecuteNonQuery();
                        map.Parameters["$source"].Value = source;
                        map.Parameters["$id"].Value = id;
                        map.ExecuteNonQuery();
                        tracks++;
                        if (tracks % 1000 == 0) { progress?.Report(new(tracks, playlists, $"Reading XML · {tracks:N0} audio tracks", stream.Position, stream.Length)); lastProgress = Environment.TickCount64; }
                    }
                    reader.ReadEndElement();
                }
            }
            else if (key == "Playlists")
            {
                if (!foundTracks)
                    throw new InvalidDataException("Playlists precede Tracks; export the library again using iTunes.");
                var empty = reader.IsEmptyElement;
                reader.ReadStartElement("array");
                if (!empty)
                {
                    while (reader.MoveToContent() == XmlNodeType.Element)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var metadata = ReadValue(reader) as Dictionary<string, object?> ?? throw new InvalidDataException("Invalid playlist dictionary.");
                        if (Bool(metadata, "Movies") || Bool(metadata, "TV Shows") || Bool(metadata, "Podcasts") || Bool(metadata, "Music Videos"))
                        {
                            log.WriteLine($"Skipped non-audio playlist: {Text(metadata, "Name")}");
                            continue;
                        }
                        string smartJson = "";
                        // iTunes built-in playlists (Music, Audiobooks, Downloaded) define the media-kind rules, so they keep their saved membership.
                        if (metadata.ContainsKey("Distinguished Kind")) log.WriteLine($"Built-in iTunes playlist kept as saved membership: {Text(metadata, "Name")}");
                        else if (metadata.ContainsKey("Smart Info") || metadata.ContainsKey("Smart Criteria"))
                        {
                            if (ITunesSmartRules.TryDecode(Text(metadata, "Smart Info"), Text(metadata, "Smart Criteria"), out var smartQuery, out var reason, libraryId))
                                smartJson = JsonSerializer.Serialize(smartQuery);
                            else log.WriteLine($"Smart playlist rules not imported; saved membership only: {Text(metadata, "Name")}: {reason}");
                        }
                        ImportPlaylist(c, tx, libraryId, metadata, playlists, log, smartJson);
                        playlists++;
                        if (playlists % 25 == 0)
                            progress?.Report(new(tracks, playlists, $"Importing {playlists:N0} playlists", stream.Position, stream.Length));
                    }
                    reader.ReadEndElement();
                }
            }
            else
            {
                var value = ReadValue(reader);
                root[key] = value;
                if (key == "Library Persistent ID")
                {
                    libraryId = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
                    using var own = c.CreateCommand(); own.Transaction = tx; own.CommandText = "SELECT value FROM settings WHERE key='xml-library-id'";
                    if (own.ExecuteScalar() is string ownId && string.Equals(ownId, libraryId, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("This XML is this WBTunes library's own generated export. Import an external library XML instead.");
                }
            }
        }
        reader.ReadEndElement();
        reader.MoveToContent();
        reader.ReadEndElement();
        while (reader.Read())
        {
        } // Validate the complete document before committing.
        if (!foundTracks)
            throw new InvalidDataException("The XML file does not contain an iTunes Tracks dictionary.");
        ValidateImportedPlaylistReferences(c, tx, libraryId, log);
        StartImportedSelections(c, tx);
        var categorized = ClassifyMediaCategories(c, tx);
        if (categorized > 0) log.WriteLine($"Library sections updated for {categorized} tracks (audiobooks and voice memos are kept apart from music).");
        cancellationToken.ThrowIfCancellationRequested();
        using var settings = c.CreateCommand();
        settings.Transaction = tx;
        settings.CommandText = "INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
        settings.Parameters.AddWithValue("$k", "itunes:" + libraryId);
        settings.Parameters.AddWithValue("$v", JsonSerializer.Serialize(root));
        settings.ExecuteNonQuery();
        tx.Commit();
        progress?.Report(new(tracks, playlists, $"Imported {tracks:N0} audio tracks and {playlists:N0} playlists"));
        log.WriteLine($"Completed: {tracks} audio tracks, {playlists} playlists, {skipped} excluded tracks.");
        return new(tracks, playlists, skipped, logPath);
    }
    private static void ValidateImportedPlaylistReferences(SqliteConnection c, SqliteTransaction tx, string libraryId, TextWriter log)
    {
        var entries = new Dictionary<string, (long Id, string Name, bool Folder, bool Smart, string Json, bool Edited)>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx; cmd.CommandText = "SELECT id,library_id,persistent_id,name,is_folder,is_smart,smart_rules_json,locally_edited FROM playlists";
            using var r = cmd.ExecuteReader();
            while (r.Read()) entries[r.GetString(1) + "\0" + r.GetString(2)] = (r.GetInt64(0), r.GetString(3), r.GetInt64(4) != 0, r.GetInt64(5) != 0, r.GetString(6), r.GetInt64(7) != 0);
        }
        static IEnumerable<SmartRule> References(SmartRuleGroup? group)
        {
            if (group == null) yield break;
            foreach (var rule in group.Rules) if (rule.Field is "Playlist" or "MediaKind") yield return rule;
            foreach (var child in group.Groups) foreach (var rule in References(child)) yield return rule;
        }
        bool Valid(string key, HashSet<string> path, out string reason)
        {
            if (!entries.TryGetValue(key, out var entry) || entry.Folder) { reason = "a referenced playlist is missing or is a folder"; return false; }
            if (!entry.Smart) { reason = ""; return true; }
            if (string.IsNullOrWhiteSpace(entry.Json)) { reason = "a referenced smart playlist has unsupported rules"; return false; }
            if (!path.Add(key)) { reason = "playlist references form a cycle"; return false; }
            try
            {
                var query = JsonSerializer.Deserialize<TrackQuery>(entry.Json);
                foreach (var reference in References(query?.RuleGroup))
                {
                    if (reference.Field == "MediaKind")
                    {
                        if (reference.Value is "ExcludedVideo" or "ExcludedPodcast") continue;
                        var flag = reference.Value == "Music" ? "Music" : "Audiobooks";
                        using var lookup = c.CreateCommand(); lookup.Transaction = tx;
                        lookup.CommandText = "SELECT 1 FROM playlists WHERE library_id=$lib AND json_valid(raw_metadata) AND json_extract(raw_metadata,$.path)=1 AND json_extract(raw_metadata,'$.WBTunesHasPlaylistItems')=1 LIMIT 1".Replace("$.path", "'$." + flag + "'");
                        lookup.Parameters.AddWithValue("$lib", reference.SourceLibraryId);
                        if (lookup.ExecuteScalar() == null) { reason = "the iTunes media category membership list is missing"; return false; }
                        if (reference.Operator == "isNot")
                        {
                            lookup.CommandText = lookup.CommandText.Replace("'$." + flag + "'", "'$." + (flag == "Music" ? "Audiobooks" : "Music") + "'");
                            if (lookup.ExecuteScalar() == null) { reason = "the iTunes media category membership list is incomplete"; return false; }
                        }
                    }
                    else if (!Valid(reference.SourceLibraryId + "\0" + reference.Value, path, out reason)) return false;
                }
                reason = ""; return true;
            }
            finally { path.Remove(key); }
        }
        foreach (var (key, entry) in entries)
        {
            if (!key.StartsWith(libraryId + "\0", StringComparison.OrdinalIgnoreCase) || !entry.Smart || entry.Edited || string.IsNullOrEmpty(entry.Json)) continue;
            if (Valid(key, new HashSet<string>(StringComparer.OrdinalIgnoreCase), out var reason)) continue;
            using var disable = c.CreateCommand(); disable.Transaction = tx; disable.CommandText = "UPDATE playlists SET smart_rules_json='' WHERE id=$id AND locally_edited=0"; disable.Parameters.AddWithValue("$id", entry.Id); disable.ExecuteNonQuery();
            log.WriteLine($"Smart playlist rules not imported; saved membership only: {entry.Name}: {reason}.");
        }
    }
    private static SqliteCommand BuildTrackUpsert(SqliteConnection c, SqliteTransaction tx)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        var editable = new[] { "title", "artist", "album_artist", "album", "genre", "composer", "grouping_name", "sort_title", "sort_artist", "sort_album", "sort_album_artist", "sort_composer", "track_number", "track_count", "disc_number", "disc_count", "year", "rating", "location", "comments", "compilation", "enabled" };
        var update = string.Join(",", editable.Select(col => $"{col}=CASE WHEN EXISTS(SELECT 1 FROM json_each(tracks.edited_fields_json) WHERE value='{col}') THEN tracks.{col} ELSE excluded.{col} END"));
        cmd.CommandText = $"""
        INSERT INTO tracks(library_id,persistent_id,title,artist,album_artist,album,genre,composer,grouping_name,sort_title,sort_artist,sort_album,sort_album_artist,sort_composer,
        track_number,track_count,disc_number,disc_count,year,rating,location,comments,compilation,enabled,imported_plays,skip_count,duration_ms,file_size_bytes,kind,date_added,last_played,bit_rate,sample_rate)
        VALUES($lib,$pid,$title,$artist,$albumArtist,$album,$genre,$composer,$grouping,$sortTitle,$sortArtist,$sortAlbum,$sortAlbumArtist,$sortComposer,$track,$trackCount,$disc,$discCount,$year,$rating,
        $location,$comments,$compilation,$enabled,$plays,$skips,$duration,$fileSize,$kind,$added,$last,{RawRate("$raw", "Bit Rate")},{RawRate("$raw", "Sample Rate")})
        ON CONFLICT(library_id,persistent_id) DO UPDATE SET
        """ + " " + update + ",imported_plays=max(tracks.imported_plays,excluded.imported_plays),skip_count=max(tracks.skip_count,excluded.skip_count),duration_ms=excluded.duration_ms,file_size_bytes=excluded.file_size_bytes,kind=excluded.kind,date_added=excluded.date_added,last_played=max(coalesce(tracks.last_played,''),excluded.last_played),bit_rate=excluded.bit_rate,sample_rate=excluded.sample_rate RETURNING id;";
        TrackParameters(cmd, new());
        foreach (var name in new[] { "lib", "pid", "plays", "skips", "duration", "fileSize", "kind", "added", "last", "raw" })
            cmd.Parameters.AddWithValue("$" + name, "");
        cmd.Prepare();
        return cmd;
    }
    private static void SetTrackUpsert(SqliteCommand cmd, Track t, string libraryId, Dictionary<string, object?> raw)
    {
        foreach (var (name, value) in new (string, object)[] { ("lib", libraryId), ("pid", t.PersistentId), ("title", t.Title), ("artist", t.Artist), ("albumArtist", t.AlbumArtist), ("album", t.Album), ("genre", t.Genre), ("composer", t.Composer), ("grouping", t.Grouping), ("sortTitle", t.SortTitle), ("sortArtist", t.SortArtist), ("sortAlbum", t.SortAlbum), ("sortAlbumArtist", t.SortAlbumArtist), ("sortComposer", t.SortComposer), ("track", t.TrackNumber), ("trackCount", t.TrackCount), ("disc", t.DiscNumber), ("discCount", t.DiscCount), ("year", t.Year), ("rating", t.Rating), ("location", t.Location), ("comments", t.Comments), ("compilation", t.Compilation ? 1 : 0), ("enabled", t.Enabled ? 1 : 0), ("plays", t.PlayCount), ("skips", t.SkipCount), ("duration", t.DurationMs), ("fileSize", Number(raw, "Size")), ("kind", t.Kind), ("added", D(t.DateAdded)), ("last", D(t.LastPlayed)), ("raw", JsonSerializer.Serialize(raw)) })
            cmd.Parameters["$" + name].Value = value;
    }
    private static void ImportPlaylist(SqliteConnection c, SqliteTransaction tx, string libraryId, Dictionary<string, object?> raw, long ordinal, TextWriter log, string smartJson)
    {
        var pid = Text(raw, "Playlist Persistent ID");
        if (pid == "")
            pid = "playlist:" + Text(raw, "Playlist ID") + ":" + ordinal;
        using (var deleted = c.CreateCommand())
        {
            deleted.Transaction = tx;
            deleted.CommandText = "SELECT 1 FROM deleted_playlists WHERE library_id=$library AND persistent_id=$persistent";
            deleted.Parameters.AddWithValue("$library", libraryId); deleted.Parameters.AddWithValue("$persistent", pid);
            if (deleted.ExecuteScalar() is not null) { log.WriteLine($"Skipped previously deleted playlist: {Text(raw, "Name")}"); return; }
        }
        // Keep an existing regular playlist intact when the imported version differs.
        // A content-derived identity makes repeated imports of the same version idempotent.
        if (!Bool(raw, "Folder") && !raw.ContainsKey("Smart Info") && !raw.ContainsKey("Smart Criteria"))
        {
            using var existing = c.CreateCommand(); existing.Transaction = tx;
            existing.CommandText = "SELECT id,name,parent_persistent_id,is_folder,is_smart FROM playlists WHERE library_id=$lib AND persistent_id=$pid";
            existing.Parameters.AddWithValue("$lib", libraryId); existing.Parameters.AddWithValue("$pid", pid);
            long existingId = 0; string existingName = "", existingParent = ""; bool regular = false;
            using (var r = existing.ExecuteReader()) if (r.Read()) { existingId = r.GetInt64(0); existingName = r.GetString(1); existingParent = r.GetString(2); regular = r.GetInt64(3) == 0 && r.GetInt64(4) == 0; }
            if (existingId != 0 && regular)
            {
                var incoming = new List<long>();
                using var lookup = c.CreateCommand(); lookup.Transaction = tx;
                lookup.CommandText = "SELECT track_id FROM import_track_map WHERE source_id=$source"; lookup.Parameters.AddWithValue("$source", "");
                if (raw.TryGetValue("Playlist Items", out var sourceItems) && sourceItems is List<object?> sourceList)
                    foreach (var item in sourceList.OfType<Dictionary<string, object?>>()) { lookup.Parameters["$source"].Value = Text(item, "Track ID"); if (lookup.ExecuteScalar() is long trackId) incoming.Add(trackId); }
                using var current = c.CreateCommand(); current.Transaction = tx;
                current.CommandText = "SELECT track_id FROM playlist_items WHERE playlist_id=$id ORDER BY position"; current.Parameters.AddWithValue("$id", existingId);
                var oldItems = new List<long>(); using (var r = current.ExecuteReader()) while (r.Read()) oldItems.Add(r.GetInt64(0));
                if (existingName != Text(raw, "Name") || existingParent != Text(raw, "Parent Persistent ID") || !oldItems.SequenceEqual(incoming))
                {
                    var signature = JsonSerializer.Serialize(new { Name = Text(raw, "Name"), Parent = Text(raw, "Parent Persistent ID"), Items = incoming });
                    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(signature)));
                    pid += ":duplicate:" + hash;
                    raw = new Dictionary<string, object?>(raw) { ["Name"] = Text(raw, "Name") + " (Imported duplicate)" };
                    log.WriteLine($"Imported differing playlist as duplicate: {Text(raw, "Name")}");
                }
            }
        }
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
        INSERT INTO playlists(library_id,persistent_id,name,parent_persistent_id,is_folder,is_smart,raw_metadata,smart_rules_json)
        VALUES($lib,$pid,$name,$parent,$folder,$smart,$raw,$rules)
        ON CONFLICT(library_id,persistent_id) DO UPDATE SET
        name=CASE WHEN playlists.locally_edited=0 THEN excluded.name ELSE playlists.name END,
        parent_persistent_id=CASE WHEN playlists.locally_edited=0 THEN excluded.parent_persistent_id ELSE playlists.parent_persistent_id END,is_folder=excluded.is_folder,is_smart=excluded.is_smart,raw_metadata=excluded.raw_metadata,
        smart_rules_json=CASE WHEN playlists.locally_edited=0 OR (playlists.is_smart=1 AND playlists.smart_rules_json='' AND excluded.smart_rules_json<>'') THEN excluded.smart_rules_json ELSE playlists.smart_rules_json END
        RETURNING id,locally_edited;
        """;
        cmd.Parameters.AddWithValue("$lib", libraryId);
        cmd.Parameters.AddWithValue("$pid", pid);
        cmd.Parameters.AddWithValue("$name", Text(raw, "Name"));
        cmd.Parameters.AddWithValue("$parent", Text(raw, "Parent Persistent ID"));
        cmd.Parameters.AddWithValue("$folder", Bool(raw, "Folder") ? 1 : 0);
        cmd.Parameters.AddWithValue("$rules", smartJson);
        cmd.Parameters.AddWithValue("$smart", raw.ContainsKey("Smart Info") || raw.ContainsKey("Smart Criteria") ? 1 : 0);
        // Preserve opaque Apple smart data and all non-item metadata, without duplicating massive item arrays.
        var preserved = raw.Where(kv => kv.Key != "Playlist Items").ToDictionary(kv => kv.Key, kv => kv.Value);
        preserved["WBTunesHasPlaylistItems"] = raw.ContainsKey("Playlist Items");
        cmd.Parameters.AddWithValue("$raw", JsonSerializer.Serialize(preserved));
        long id;
        bool edited;
        using (var r = cmd.ExecuteReader())
        {
            r.Read();
            id = r.GetInt64(0);
            edited = r.GetInt64(1) != 0;
        }
        if (edited)
            return;
        cmd.Parameters.Clear();
        cmd.CommandText = "DELETE FROM playlist_items WHERE playlist_id=$p";
        cmd.Parameters.AddWithValue("$p", id);
        cmd.ExecuteNonQuery();
        cmd.CommandText = "INSERT INTO playlist_items(playlist_id,position,track_id) SELECT $p,$pos,track_id FROM import_track_map WHERE source_id=$source";
        cmd.Parameters.AddWithValue("$pos", 0L);
        cmd.Parameters.AddWithValue("$source", "");
        cmd.Prepare();
        if (raw.TryGetValue("Playlist Items", out var items) && items is List<object?> list)
        {
            long pos = 0;
            foreach (var item in list.OfType<Dictionary<string, object?>>())
            {
                cmd.Parameters["$pos"].Value = pos++;
                cmd.Parameters["$source"].Value = Text(item, "Track ID");
                if (cmd.ExecuteNonQuery() == 0)
                    log.WriteLine($"Playlist {Text(raw, "Name")}: track ID {Text(item, "Track ID")} was not imported.");
            }
        }
    }
    private static object? ReadValue(XmlReader r, int depth = 0)
    {
        if (depth > 64)
            throw new InvalidDataException("Property list nesting exceeds 64 levels.");
        r.MoveToContent();
        var type = r.LocalName;
        if (type == "dict")
        {
            var result = new Dictionary<string, object?>();
            var empty = r.IsEmptyElement;
            r.ReadStartElement();
            if (empty)
                return result;
            while (r.MoveToContent() == XmlNodeType.Element)
            {
                var key = r.ReadElementContentAsString("key", "");
                result[key] = ReadValue(r, depth + 1);
            }
            r.ReadEndElement();
            return result;
        }
        if (type == "array")
        {
            var result = new List<object?>();
            var empty = r.IsEmptyElement;
            r.ReadStartElement();
            if (empty)
                return result;
            while (r.MoveToContent() == XmlNodeType.Element)
                result.Add(ReadValue(r, depth + 1));
            r.ReadEndElement();
            return result;
        }
        if (type is "true" or "false")
        {
            r.Skip();
            return type == "true";
        }
        if (type is "string" or "date" or "data" or "integer" or "real")
        {
            var text = r.ReadElementContentAsString();
            return type switch
            {
                "integer" => long.Parse(text, CultureInfo.InvariantCulture),
                "real" => double.Parse(text, CultureInfo.InvariantCulture),
                _ => text
            };
        }
        throw new InvalidDataException($"Unsupported property-list element: {type}");
    }
    private static string Text(Dictionary<string, object?> d, string key) => d.TryGetValue(key, out var value) ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? "" : "";
    private static long Number(Dictionary<string, object?> d, string key) => long.TryParse(Text(d, key), out var n) ? n : 0;
    private static bool Bool(Dictionary<string, object?> d, string key) => d.TryGetValue(key, out var v) && v is true;
    private static bool IsAudio(Dictionary<string, object?> d)
    {
        if (Bool(d, "Podcast") || Bool(d, "Movie") || Bool(d, "TV Show") || Bool(d, "Music Video") || Bool(d, "Has Video"))
            return false;
        var kind = Text(d, "Kind");
        return !kind.Contains("video", StringComparison.OrdinalIgnoreCase) && !kind.Contains("movie", StringComparison.OrdinalIgnoreCase);
    }
    private static Track FromMetadata(Dictionary<string, object?> d) => new()
    {
        PersistentId = Text(d, "Persistent ID"),
        Title = Text(d, "Name"),
        Artist = Text(d, "Artist"),
        AlbumArtist = Text(d, "Album Artist"),
        Album = Text(d, "Album"),
        Genre = Text(d, "Genre"),
        Composer = Text(d, "Composer"),
        Grouping = Text(d, "Grouping"),
        SortTitle = Text(d, "Sort Name"),
        SortArtist = Text(d, "Sort Artist"),
        SortAlbum = Text(d, "Sort Album"),
        SortAlbumArtist = Text(d, "Sort Album Artist"),
        SortComposer = Text(d, "Sort Composer"),
        TrackNumber = (int)Number(d, "Track Number"),
        TrackCount = (int)Number(d, "Track Count"),
        DiscNumber = (int)Number(d, "Disc Number"),
        DiscCount = (int)Number(d, "Disc Count"),
        Year = (int)Number(d, "Year"),
        Rating = (int)Number(d, "Rating"),
        PlayCount = Number(d, "Play Count"),
        SkipCount = Number(d, "Skip Count"),
        DurationMs = Number(d, "Total Time"),
        Location = ResolveLocation(Text(d, "Location")),
        Kind = Text(d, "Kind"),
        Comments = Text(d, "Comments"),
        DateAdded = ParseDate(Text(d, "Date Added")),
        LastPlayed = ParseDate(Text(d, "Play Date UTC")),
        Compilation = Bool(d, "Compilation"),
        Enabled = !Bool(d, "Disabled")
    };
    public static string ResolveLocation(string location)
    {
        if (string.IsNullOrEmpty(location))
            return "";
        if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            // iTunes uses file://localhost/M:/Music/... on Windows. Uri.LocalPath treats localhost as a local host.
            var path = uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(uri.AbsolutePath) : uri.LocalPath;
            if (path.StartsWith('\\') && path.Length >= 4 && char.IsLetter(path[1]) && path[2] == ':')
                path = path[1..];
            if (path.StartsWith('/') && path.Length >= 4 && char.IsLetter(path[1]) && path[2] == ':')
                path = path[1..];
            return path.Replace('/', Path.DirectorySeparatorChar);
        }
        return location;
    }
}
