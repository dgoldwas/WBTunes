using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Xml;

namespace WBTunes.Core;

/// <summary>How far a library XML export has got. Tracks are written first, then playlists. A smart playlist scans the whole library, so it takes far
/// longer than a plain one, and the time spent on each kind is reported so the caller can estimate what is left.</summary>
public readonly record struct XmlExportProgress(XmlExportStage Stage, long TracksWritten, long TrackCount, int SmartPlaylistsWritten, int SmartPlaylistCount,
    int PlainPlaylistsWritten, int PlainPlaylistCount, TimeSpan TrackTime, TimeSpan SmartPlaylistTime, TimeSpan PlainPlaylistTime)
{
    public int PlaylistsWritten => SmartPlaylistsWritten + PlainPlaylistsWritten;
    public int PlaylistCount => SmartPlaylistCount + PlainPlaylistCount;
}

/// <summary>Saving covers ending the file, forcing it to disk and swapping it in for the last export.</summary>
public enum XmlExportStage { Starting, Tracks, Playlists, Saving, Finished }

/// <summary>What a published library XML was made from: the export generation it lists and when its snapshot of the library was taken.</summary>
public sealed record XmlExportStamp(long Generation, DateTime SnapshotStartedUtc);

public sealed partial class LibraryStore
{
    /// <summary>Atomically publishes one consistent iTunes-compatible library snapshot.</summary>
    public void ExportXml(string path, CancellationToken cancellationToken = default, IProgress<XmlExportProgress>? progress = null)
    {
        path = Path.GetFullPath(path);
        if (string.Equals(path, DatabasePath, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("The XML path cannot be the database.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var mutexName = "Local\\WBTunesXml-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        using var mutex = new Mutex(false, mutexName);
        bool acquired = false;
        try
        {
            while (!acquired) { cancellationToken.ThrowIfCancellationRequested(); try { acquired = mutex.WaitOne(250); } catch (AbandonedMutexException) { acquired = true; } }
            ExportXmlLocked(path, cancellationToken, progress);
        }
        finally { if (acquired) mutex.ReleaseMutex(); }
    }

    /// <summary>Appends one line per export to xml-export.log beside the database, keeping the last 200. Never throws.</summary>
    private void WriteExportLog(TimeSpan total, List<(string Name, TimeSpan Time)> steps, string slowestPlaylist, TimeSpan slowestPlaylistTime, XmlExportProgress state, string outcome)
    {
        try
        {
            static string Seconds(TimeSpan time) => time.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + "s";
            var parts = steps.Select(step => step.Name == "playlists" && slowestPlaylist.Length > 0 ? $"{step.Name} {Seconds(step.Time)} (slowest: {slowestPlaylist} {Seconds(slowestPlaylistTime)})" : $"{step.Name} {Seconds(step.Time)}");
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  total {Seconds(total)} · {string.Join(" · ", parts)} · {state.TracksWritten:N0} songs, {state.PlaylistsWritten:N0} playlists · {outcome}";
            var log = Path.Combine(Path.GetDirectoryName(DatabasePath)!, "xml-export.log");
            var lines = File.Exists(log) ? File.ReadAllLines(log).ToList() : new List<string>();
            lines.Add(line);
            File.WriteAllLines(log, lines.Skip(Math.Max(0, lines.Count - 200)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Raised whenever what the export writes changes, so a file written by an older WBTunes is never taken as current.</summary>
    private const long XmlExportFormat = 1;

    /// <summary>Reads what an existing library XML was made from, or null when it isn't this database's export in the current format, or can't be read.
    /// When its generation matches <see cref="LibraryChangeMonitor.ExportGeneration"/>, it already lists the library as it is, apart from date-based smart
    /// playlists, which <see cref="RelativeSmartRulesMayHaveChanged"/> checks from the snapshot time.</summary>
    public XmlExportStamp? ReadXmlExportStamp(string path)
    {
        try
        {
            path = Path.GetFullPath(path);
            string libraryId;
            using (var connection = Open())
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "SELECT value FROM settings WHERE key='xml-library-id'";
                if (cmd.ExecuteScalar() is not string id) return null;
                libraryId = id;
            }
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreWhitespace = true });
            reader.MoveToContent(); reader.ReadStartElement("plist"); reader.MoveToContent(); reader.ReadStartElement("dict");
            string foundId = "", database = ""; bool marker = false; long? generation = null, format = null; DateTime? snapshot = null;
            while (reader.MoveToContent() == XmlNodeType.Element && reader.LocalName == "key")
            {
                var key = reader.ReadElementContentAsString("key", ""); reader.MoveToContent();
                if (key == "Tracks") break;
                switch (key)
                {
                    case "Library Persistent ID": foundId = reader.ReadElementContentAsString(); break;
                    case "WBTunes Database Path": database = reader.ReadElementContentAsString(); break;
                    case "WBTunes Export": marker = reader.LocalName == "true"; reader.Skip(); break;
                    case "WBTunes Generation": generation = long.Parse(reader.ReadElementContentAsString(), CultureInfo.InvariantCulture); break;
                    case "WBTunes Export Format": format = long.Parse(reader.ReadElementContentAsString(), CultureInfo.InvariantCulture); break;
                    case "WBTunes Snapshot Started": snapshot = DateTime.Parse(reader.ReadElementContentAsString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal); break;
                    default: reader.Skip(); break;
                }
            }
            if (!marker || format != XmlExportFormat || generation is not { } g || snapshot is not { } started) return null;
            if (!string.Equals(foundId, libraryId, StringComparison.OrdinalIgnoreCase) || !string.Equals(Path.GetFullPath(database), Path.GetFullPath(DatabasePath), StringComparison.OrdinalIgnoreCase)) return null;
            return new XmlExportStamp(g, started);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or InvalidOperationException or FormatException or OverflowException or ArgumentException or SqliteException) { return null; }
    }

    private static bool IsOwnExport(string path, string libraryId)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreWhitespace = true });
            reader.MoveToContent(); reader.ReadStartElement("plist"); reader.MoveToContent(); reader.ReadStartElement("dict");
            string foundId = ""; bool marker = false;
            while (reader.MoveToContent() == XmlNodeType.Element && reader.LocalName == "key")
            {
                var key = reader.ReadElementContentAsString("key", ""); reader.MoveToContent();
                if (key == "Tracks") break;
                if (key == "Library Persistent ID") foundId = reader.ReadElementContentAsString();
                else if (key == "WBTunes Export") { marker = reader.LocalName == "true"; reader.Skip(); }
                else reader.Skip();
            }
            return marker && string.Equals(foundId, libraryId, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or XmlException or InvalidOperationException) { return false; }
    }

    /// <summary>An export interrupted mid-write (WBTunes closed or the computer shut down) leaves its temporary file behind, each as large as the library XML.</summary>
    private static void RemoveAbandonedExports(string path)
    {
        var prefix = Path.GetFileName(path) + ".";
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, prefix + "*.tmp"))
        {
            var name = Path.GetFileName(file);
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
            var id = name[prefix.Length..^4];
            // Only this exporter's own temporary names, and none that another export could still be finishing.
            if (id.Length != 32 || !id.All(Uri.IsHexDigit) || File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddMinutes(-10)) continue;
            try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void ExportXmlLocked(string path, CancellationToken cancellationToken, IProgress<XmlExportProgress>? progress)
    {
        // Reported at most every tenth of a second, and at each stage change, so a large library doesn't flood the caller.
        var state = new XmlExportProgress(XmlExportStage.Starting, 0, 0, 0, 0, 0, 0, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);
        long lastReport = 0;
        void Report(bool force = false)
        {
            if (progress == null) return;
            var now = Environment.TickCount64;
            if (!force && now - lastReport < 100) return;
            lastReport = now; progress.Report(state);
        }
        // How long each step took, appended to xml-export.log beside the library so a slow export can be traced to its step.
        var steps = new List<(string Name, TimeSpan Time)>(); var stepClock = System.Diagnostics.Stopwatch.StartNew(); var totalClock = System.Diagnostics.Stopwatch.StartNew();
        void Step(string name) { steps.Add((name, stepClock.Elapsed)); stepClock.Restart(); }
        var slowestPlaylist = ""; var slowestPlaylistTime = TimeSpan.Zero; var outcome = "ok";
        Report(true);
        RemoveAbandonedExports(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var connection = Open();
            using (var identity = connection.CreateCommand())
            {
                identity.CommandText = "INSERT INTO settings(key,value) VALUES('xml-library-id',$id) ON CONFLICT(key) DO NOTHING";
                identity.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N")[..16].ToUpperInvariant()); identity.ExecuteNonQuery();
            }
            // Only the short bookkeeping below takes the write lock. Writing the file can take tens of seconds on a large
            // library, so it reads from a separate snapshot and never blocks edits or play counts.
            string libraryId;
            long generation;
            using (var bookkeeping = connection.BeginTransaction())
            {
                using (var cmd = connection.CreateCommand()) { cmd.Transaction = bookkeeping; cmd.CommandText = "SELECT value FROM settings WHERE key='xml-library-id'"; libraryId = (string)cmd.ExecuteScalar()!; }
                if (libraryId.Length != 16 || libraryId.Any(c => !((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F'))))
                    throw new InvalidDataException("The WBTunes library persistent ID must be 16 uppercase hexadecimal characters. Restore the original database identity before exporting.");
                if (File.Exists(path) && !IsOwnExport(path, libraryId))
                    throw new IOException($"The existing XML is not this library's generated export: {path}. Choose a different file or move the existing file before publishing.");
                AssignExportIds(connection, bookkeeping, "tracks", "export_track_ids", "track_id");
                AssignExportIds(connection, bookkeeping, "playlists", "export_playlist_ids", "playlist_id");
                using (var registration = connection.CreateCommand())
                {
                    registration.Transaction = bookkeeping;
                    registration.CommandText = "INSERT INTO radiostudio_exports(xml_path,library_id) VALUES($path,$id) ON CONFLICT(xml_path) DO UPDATE SET library_id=excluded.library_id WHERE radiostudio_exports.library_id<>excluded.library_id";
                    registration.Parameters.AddWithValue("$path", path); registration.Parameters.AddWithValue("$id", libraryId); registration.ExecuteNonQuery();
                }
                // Recorded with the IDs, so a change made while the file is written still counts as newer than this export.
                using (var version = connection.CreateCommand()) { version.Transaction = bookkeeping; version.CommandText = "SELECT value FROM radiostudio_generation WHERE id=1"; generation = Convert.ToInt64(version.ExecuteScalar()); }
                bookkeeping.Commit();
            }
            // Taken before the snapshot begins, so date-based smart rules are checked from no later than the moment the file shows.
            var snapshotStarted = DateTime.UtcNow;
            Step("prepare");
            using var transaction = connection.BeginTransaction(deferred: true);
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072))
            using (var writer = XmlWriter.Create(file, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, CloseOutput = false }))
            {
                void Key(string key) => writer.WriteElementString("key", key);
                void String(string key, string? value) { if (string.IsNullOrEmpty(value)) return; Key(key); writer.WriteElementString("string", value); }
                void Number(string key, long value) { if (value == 0) return; Key(key); writer.WriteElementString("integer", value.ToString(CultureInfo.InvariantCulture)); }
                void Boolean(string key, bool value) { if (!value) return; Key(key); writer.WriteStartElement("true"); writer.WriteEndElement(); }
                void Date(string key, DateTime? value) { if (value is null) return; Key(key); writer.WriteElementString("date", value.Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)); }
                writer.WriteStartDocument(); writer.WriteStartElement("plist"); writer.WriteAttributeString("version", "1.0"); writer.WriteStartElement("dict");
                Number("Major Version", 1); Number("Minor Version", 1); String("Application Version", "WBTunes"); String("Library Persistent ID", libraryId); Boolean("WBTunes Export", true);
                Number("WBTunes Integration Version", 1); String("WBTunes Database Path", DatabasePath);
                Key("WBTunes Generation"); writer.WriteElementString("integer", generation.ToString(CultureInfo.InvariantCulture));
                Number("WBTunes Export Format", XmlExportFormat);
                // Rounded down to the second, which only makes the date-based check start a little earlier.
                Key("WBTunes Snapshot Started"); writer.WriteElementString("date", snapshotStarted.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
                using (var count = connection.CreateCommand()) { count.Transaction = transaction; count.CommandText = "SELECT count(*) FROM export_track_ids"; state = state with { Stage = XmlExportStage.Tracks, TrackCount = Convert.ToInt64(count.ExecuteScalar()) }; }
                Report(true); var trackClock = System.Diagnostics.Stopwatch.StartNew();
                Key("Tracks"); writer.WriteStartElement("dict");
                var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = connection.CreateCommand())
                {
                    cmd.Transaction = transaction; cmd.CommandText = $"SELECT {TrackColumns}, e.export_id, t.is_protected FROM tracks t JOIN export_track_ids e ON e.track_id=t.id ORDER BY t.id";
                    using var reader = cmd.ExecuteReader(); long written = 0; var readTrack = TrackReader(reader); int exportIdColumn = reader.GetOrdinal("export_id"), protectedColumn = reader.GetOrdinal("is_protected");
                    while (reader.Read())
                    {
                        cancellationToken.ThrowIfCancellationRequested(); var track = readTrack(reader);
                        var exportId = reader.GetString(exportIdColumn);
                        if (!identities.Add(exportId)) throw new InvalidDataException("Duplicate track export ID.");
                        writer.WriteElementString("key", track.Id.ToString(CultureInfo.InvariantCulture)); writer.WriteStartElement("dict");
                        Number("Track ID", track.Id); String("Persistent ID", exportId);
                        String("Name", string.IsNullOrWhiteSpace(track.Title) ? (Path.GetFileNameWithoutExtension(track.Location) is { Length: > 0 } name ? name : "Untitled") : track.Title);
                        String("Artist", track.Artist); String("Album Artist", track.AlbumArtist); String("Album", track.Album); String("Composer", track.Composer); String("Genre", track.Genre); String("Grouping", track.Grouping); String("Comments", track.Comments);
                        String("Sort Name", track.SortTitle); String("Sort Artist", track.SortArtist); String("Sort Album Artist", track.SortAlbumArtist); String("Sort Album", track.SortAlbum); String("Sort Composer", track.SortComposer);
                        Number("Track Number", track.TrackNumber); Number("Track Count", track.TrackCount); Number("Disc Number", track.DiscNumber); Number("Disc Count", track.DiscCount); Number("Year", track.Year); Number("Rating", track.Rating); Number("Bit Rate", track.BitRateKbps); Number("Sample Rate", track.SampleRate); Number("Total Time", track.DurationMs); Number("Size", track.FileSizeBytes); Number("Play Count", track.PlayCount); Number("Skip Count", track.SkipCount);
                        Boolean("Compilation", track.Compilation); Boolean("Disabled", !track.Enabled); String("Kind", track.Kind); Date("Date Added", track.DateAdded);
                        // Only non-music tracks carry a section, so consumers such as RadioStudio can keep them out of music features.
                        if (track.MediaCategory != MediaCategories.Music && MediaCategories.IsValid(track.MediaCategory)) String("WBTunes Section", track.MediaCategory);
                        Date("Play Date UTC", track.LastPlayed);
                        if (!string.IsNullOrWhiteSpace(track.Location))
                        {
                            if (!Path.IsPathFullyQualified(track.Location)) throw new InvalidDataException($"The track location is not an absolute path: {track.Location}");
                            String("Location", new Uri(Path.GetFullPath(track.Location)).AbsoluteUri);
                        }
                        Boolean("Protected", reader.GetInt64(protectedColumn) != 0);
                        writer.WriteEndElement();
                        if ((++written & 255) == 0) { state = state with { TracksWritten = written, TrackTime = trackClock.Elapsed }; Report(); }
                    }
                }
                Step("tracks");
                writer.WriteEndElement(); Key("Playlists"); writer.WriteStartElement("array");
                var playlists = new List<(long Id, string Pid, string Parent, string Name, bool Folder, string Rules)>();
                var playlistIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = connection.CreateCommand())
                {
                    cmd.Transaction = transaction; cmd.CommandText = "SELECT p.*, e.export_id, coalesce(pe.export_id,'') AS parent_export_id FROM playlists p JOIN export_playlist_ids e ON e.playlist_id=p.id LEFT JOIN playlists parent ON parent.library_id=p.library_id AND parent.persistent_id=p.parent_persistent_id LEFT JOIN export_playlist_ids pe ON pe.playlist_id=parent.id ORDER BY p.id";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var pid = S(r, "export_id");
                        if (string.IsNullOrWhiteSpace(pid) || !playlistIds.Add(pid)) throw new InvalidDataException("Two playlists have the same persistent ID. Resolve duplicate source IDs before exporting to RadioStudio.");
                        playlists.Add((N(r, "id"), pid, S(r, "parent_export_id"), S(r, "name"), N(r, "is_folder") != 0, S(r, "smart_rules_json")));
                    }
                }
                // The track count was read in the same snapshot, so the tracks written match it exactly.
                state = state with { Stage = XmlExportStage.Playlists, TracksWritten = state.TrackCount, TrackTime = trackClock.Elapsed,
                    SmartPlaylistCount = playlists.Count(p => !p.Folder && !string.IsNullOrEmpty(p.Rules)), PlainPlaylistCount = playlists.Count(p => p.Folder || string.IsNullOrEmpty(p.Rules)) };
                Report(true);
                foreach (var playlist in playlists)
                {
                    var playlistClock = System.Diagnostics.Stopwatch.StartNew(); var smart = !playlist.Folder && !string.IsNullOrEmpty(playlist.Rules);
                    cancellationToken.ThrowIfCancellationRequested(); writer.WriteStartElement("dict");
                    Number("Playlist ID", playlist.Id); String("Playlist Persistent ID", playlist.Pid); String("Parent Persistent ID", playlist.Parent); String("Name", playlist.Name); Boolean("Folder", playlist.Folder);
                    if (!playlist.Folder)
                    {
                        Key("Playlist Items"); writer.WriteStartElement("array");
                        using var cmd = connection.CreateCommand(); cmd.Transaction = transaction;
                        if (string.IsNullOrEmpty(playlist.Rules))
                        {
                            cmd.CommandText = "SELECT pi.track_id FROM playlist_items pi JOIN export_track_ids e ON e.track_id=pi.track_id WHERE pi.playlist_id=$p ORDER BY pi.position"; cmd.Parameters.AddWithValue("$p", playlist.Id);
                        }
                        else
                        {
                            var rule = JsonSerializer.Deserialize<TrackQuery>(playlist.Rules) ?? new(); rule.PlaylistId = null; if (rule.SelectionLimit != null) rule.SelectionLimit.OwnerPlaylistId = playlist.Item1;
                            // Smart rules filter the whole library, so scan the table and sort the matches; walking a sort index
                            // instead fetches every track out of order and made each smart playlist take about a second.
                            var where = Filter(rule, cmd); cmd.CommandText = $"SELECT t.id FROM tracks t NOT INDEXED JOIN export_track_ids e ON e.track_id=t.id WHERE {where} ORDER BY {SortExpression(rule)}";
                        }
                        using var reader = cmd.ExecuteReader();
                        while (reader.Read()) { cancellationToken.ThrowIfCancellationRequested(); writer.WriteStartElement("dict"); Number("Track ID", reader.GetInt64(0)); writer.WriteEndElement(); }
                        writer.WriteEndElement();
                    }
                    writer.WriteEndElement();
                    if (playlistClock.Elapsed > slowestPlaylistTime) { slowestPlaylistTime = playlistClock.Elapsed; slowestPlaylist = playlist.Name; }
                    state = smart ? state with { SmartPlaylistsWritten = state.SmartPlaylistsWritten + 1, SmartPlaylistTime = state.SmartPlaylistTime + playlistClock.Elapsed }
                        : state with { PlainPlaylistsWritten = state.PlainPlaylistsWritten + 1, PlainPlaylistTime = state.PlainPlaylistTime + playlistClock.Elapsed };
                    Report();
                }
                Step("playlists");
                state = state with { Stage = XmlExportStage.Saving }; Report(true);
                writer.WriteEndElement(); writer.WriteEndElement(); writer.WriteEndElement(); writer.WriteEndDocument(); writer.Flush(); Step("end file");
                file.Flush(true); Step("flush to disk");
            }
            Step("close file");
            transaction.Commit(); cancellationToken.ThrowIfCancellationRequested(); Step("commit");
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
            Step("replace");
            state = state with { Stage = XmlExportStage.Finished }; Report(true);
        }
        catch (OperationCanceledException) { outcome = "cancelled"; throw; }
        catch (Exception ex) { outcome = "failed: " + ex.Message; throw; }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            WriteExportLog(totalClock.Elapsed, steps, slowestPlaylist, slowestPlaylistTime, state, outcome);
        }
    }

    /// <summary>Conservatively detects time-based smart-rule membership changes since a snapshot began.</summary>
    public bool RelativeSmartRulesMayHaveChanged(DateTime snapshotStartedUtc, DateTime nowUtc)
    {
        if (nowUtc <= snapshotStartedUtc) return true;
        using var c = Open();
        using var list = c.CreateCommand();
        list.CommandText = "SELECT smart_rules_json FROM playlists WHERE smart_rules_json<>''";
        var rules = new HashSet<(string Field, long Seconds)>();
        void Visit(JsonElement item)
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                string field = "", op = "", value = "";
                foreach (var property in item.EnumerateObject())
                {
                    if (property.Name.Equals("Field", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String) field = property.Value.GetString() ?? "";
                    else if (property.Name.Equals("Operator", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String) op = property.Value.GetString() ?? "";
                    else if (property.Name.Equals("Value", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String) value = property.Value.GetString() ?? "";
                    else Visit(property.Value);
                }
                if (op is "withinLast" or "notWithinLast" && field is "DateAdded" or "LastPlayed" && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
                    rules.Add((field, seconds));
            }
            else if (item.ValueKind == JsonValueKind.Array) foreach (var child in item.EnumerateArray()) Visit(child);
        }
        using (var reader = list.ExecuteReader()) while (reader.Read()) { using var json = JsonDocument.Parse(reader.GetString(0)); Visit(json.RootElement); }
        foreach (var (field, seconds) in rules)
        {
            using var cmd = c.CreateCommand();
            var date = field == "DateAdded" ? "date_added" : "max(coalesce(last_played,''),coalesce(local_last_played,''))";
            cmd.CommandText = $"SELECT 1 FROM tracks WHERE {date}<>'' AND julianday({date}) >= julianday($start, '-' || $seconds || ' seconds') AND julianday({date}) <= julianday($end, '-' || $seconds || ' seconds') LIMIT 1";
            cmd.Parameters.AddWithValue("$start", snapshotStartedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$end", nowUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$seconds", seconds);
            if (cmd.ExecuteScalar() != null) return true;
        }
        return false;
    }

    // The source persistent IDs are also used by imports and smart rules. Never
    // change them: keep a durable, database-owned phone-protocol mapping instead.
    private static void AssignExportIds(SqliteConnection connection, SqliteTransaction tx, string source, string mapping, string foreignKey)
    {
        using var query = connection.CreateCommand();
        query.Transaction = tx;
        // This runs under the write lock at every export, and usually every row already has its ID, so SQLite finds the new rows
        // and only then are all source IDs read to check them for duplicates.
        query.CommandText = $"SELECT s.id,s.persistent_id FROM {source} s WHERE NOT EXISTS (SELECT 1 FROM {mapping} e WHERE e.{foreignKey}=s.id) ORDER BY s.id";
        var rows = new List<(long Id, string Source)>();
        using (var reader = query.ExecuteReader()) while (reader.Read()) rows.Add((reader.GetInt64(0), reader.GetString(1)));
        if (rows.Count == 0) return;
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        query.CommandText = $"SELECT persistent_id FROM {source}";
        using (var reader = query.ExecuteReader()) while (reader.Read())
        {
            var id = reader.GetString(0);
            counts[id] = counts.GetValueOrDefault(id) + 1;
        }
        foreach (var row in rows)
        {
            var candidate = row.Source.ToUpperInvariant();
            var valid = candidate.Length == 16 && candidate.All(c => (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F'));
            if (valid) valid = counts[row.Source] == 1;
            while (true)
            {
                if (!valid) candidate = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
                using (var retired = connection.CreateCommand())
                {
                    retired.Transaction = tx; retired.CommandText = "SELECT 1 FROM export_retired_ids WHERE export_id=$id UNION ALL SELECT 1 FROM " + (source == "tracks" ? "export_playlist_ids" : "export_track_ids") + " WHERE export_id=$id LIMIT 1";
                    retired.Parameters.AddWithValue("$id", candidate);
                    if (retired.ExecuteScalar() != null) { valid = false; continue; }
                }
                using var insert = connection.CreateCommand(); insert.Transaction = tx;
                insert.CommandText = $"INSERT OR IGNORE INTO {mapping}({foreignKey},export_id) VALUES($row,$id)";
                insert.Parameters.AddWithValue("$row", row.Id); insert.Parameters.AddWithValue("$id", candidate);
                if (insert.ExecuteNonQuery() == 1) break;
                valid = false;
            }
        }
    }
}
