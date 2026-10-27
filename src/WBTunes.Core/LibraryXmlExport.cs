using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Xml;

namespace WBTunes.Core;

public sealed partial class LibraryStore
{
    /// <summary>Atomically publishes one consistent iTunes-compatible library snapshot.</summary>
    public void ExportXml(string path, CancellationToken cancellationToken = default)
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
            ExportXmlLocked(path, cancellationToken);
        }
        finally { if (acquired) mutex.ReleaseMutex(); }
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

    private void ExportXmlLocked(string path, CancellationToken cancellationToken)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var connection = Open();
            using (var identity = connection.CreateCommand())
            {
                identity.CommandText = "INSERT INTO settings(key,value) VALUES('xml-library-id',$id) ON CONFLICT(key) DO NOTHING";
                identity.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N")[..16].ToUpperInvariant()); identity.ExecuteNonQuery();
            }
            using var transaction = connection.BeginTransaction(deferred: true);
            string libraryId;
            using (var cmd = connection.CreateCommand()) { cmd.Transaction = transaction; cmd.CommandText = "SELECT value FROM settings WHERE key='xml-library-id'"; libraryId = (string)cmd.ExecuteScalar()!; }
            if (File.Exists(path) && !IsOwnExport(path, libraryId))
                throw new IOException($"The existing XML is not this library's generated export: {path}. Choose a different file or move the existing file before publishing.");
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
                Key("Tracks"); writer.WriteStartElement("dict");
                var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = connection.CreateCommand())
                {
                    cmd.Transaction = transaction; cmd.CommandText = "SELECT * FROM tracks ORDER BY id";
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        cancellationToken.ThrowIfCancellationRequested(); var track = ReadTrack(reader);
                        if (string.IsNullOrWhiteSpace(track.PersistentId) || !identities.Add(track.PersistentId)) throw new InvalidDataException("Two tracks have the same persistent ID. Resolve duplicate source IDs before exporting to RadioStudio.");
                        writer.WriteElementString("key", track.Id.ToString(CultureInfo.InvariantCulture)); writer.WriteStartElement("dict");
                        Number("Track ID", track.Id); String("Persistent ID", track.PersistentId);
                        String("Name", string.IsNullOrWhiteSpace(track.Title) ? (Path.GetFileNameWithoutExtension(track.Location) is { Length: > 0 } name ? name : "Untitled") : track.Title);
                        String("Artist", track.Artist); String("Album Artist", track.AlbumArtist); String("Album", track.Album); String("Composer", track.Composer); String("Genre", track.Genre); String("Grouping", track.Grouping); String("Comments", track.Comments);
                        String("Sort Name", track.SortTitle); String("Sort Artist", track.SortArtist); String("Sort Album Artist", track.SortAlbumArtist); String("Sort Album", track.SortAlbum); String("Sort Composer", track.SortComposer);
                        Number("Track Number", track.TrackNumber); Number("Track Count", track.TrackCount); Number("Disc Number", track.DiscNumber); Number("Disc Count", track.DiscCount); Number("Year", track.Year); Number("Rating", track.Rating); Number("Bit Rate", track.BitRateKbps); Number("Sample Rate", track.SampleRate); Number("Total Time", track.DurationMs); Number("Size", track.FileSizeBytes); Number("Play Count", track.PlayCount); Number("Skip Count", track.SkipCount);
                        Boolean("Compilation", track.Compilation); Boolean("Disabled", !track.Enabled); String("Kind", track.Kind); Date("Date Added", track.DateAdded); Date("Play Date UTC", track.LastPlayed);
                        if (!string.IsNullOrWhiteSpace(track.Location))
                        {
                            if (!Path.IsPathFullyQualified(track.Location)) throw new InvalidDataException($"The track location is not an absolute path: {track.Location}");
                            String("Location", new Uri(Path.GetFullPath(track.Location)).AbsoluteUri);
                        }
                        var raw = S(reader, "raw_metadata");
                        if (!string.IsNullOrWhiteSpace(raw)) { using var json = JsonDocument.Parse(raw); if (json.RootElement.TryGetProperty("Protected", out var protectedValue) && protectedValue.ValueKind == JsonValueKind.True) Boolean("Protected", true); }
                        writer.WriteEndElement();
                    }
                }
                writer.WriteEndElement(); Key("Playlists"); writer.WriteStartElement("array");
                var playlists = new List<(long Id, string Pid, string Parent, string Name, bool Folder, string Rules)>();
                var playlistIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = connection.CreateCommand())
                {
                    cmd.Transaction = transaction; cmd.CommandText = "SELECT * FROM playlists ORDER BY id";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var pid = S(r, "persistent_id");
                        if (string.IsNullOrWhiteSpace(pid) || !playlistIds.Add(pid)) throw new InvalidDataException("Two playlists have the same persistent ID. Resolve duplicate source IDs before exporting to RadioStudio.");
                        playlists.Add((N(r, "id"), pid, S(r, "parent_persistent_id"), S(r, "name"), N(r, "is_folder") != 0, S(r, "smart_rules_json")));
                    }
                }
                foreach (var playlist in playlists)
                {
                    cancellationToken.ThrowIfCancellationRequested(); writer.WriteStartElement("dict");
                    Number("Playlist ID", playlist.Id); String("Playlist Persistent ID", playlist.Pid); String("Parent Persistent ID", playlist.Parent); String("Name", playlist.Name); Boolean("Folder", playlist.Folder);
                    if (!playlist.Folder)
                    {
                        Key("Playlist Items"); writer.WriteStartElement("array");
                        using var cmd = connection.CreateCommand(); cmd.Transaction = transaction;
                        if (string.IsNullOrEmpty(playlist.Rules))
                        {
                            cmd.CommandText = "SELECT track_id FROM playlist_items WHERE playlist_id=$p ORDER BY position"; cmd.Parameters.AddWithValue("$p", playlist.Id);
                        }
                        else
                        {
                            var rule = JsonSerializer.Deserialize<TrackQuery>(playlist.Rules) ?? new(); rule.PlaylistId = null;
                            var where = Filter(rule, cmd); cmd.CommandText = $"SELECT t.id FROM tracks t WHERE {where} ORDER BY {SortExpression(rule)}";
                        }
                        using var reader = cmd.ExecuteReader();
                        while (reader.Read()) { cancellationToken.ThrowIfCancellationRequested(); writer.WriteStartElement("dict"); Number("Track ID", reader.GetInt64(0)); writer.WriteEndElement(); }
                        writer.WriteEndElement();
                    }
                    writer.WriteEndElement();
                }
                writer.WriteEndElement(); writer.WriteEndElement(); writer.WriteEndElement(); writer.WriteEndDocument(); writer.Flush(); file.Flush(true);
            }
            transaction.Commit(); cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
