using System.Globalization;
using System.Text.Json;

namespace WBTunes.Core;

public sealed record RadioStudioEvent(string DeviceId, string EventId, string LibraryId, string TrackId, string Kind, string OccurredAt);

public sealed partial class LibraryStore
{
    /// <summary>Commit one idempotent listening event to the registered library.</summary>
    public string ApplyRadioStudioEvent(string xmlPath, RadioStudioEvent item)
    {
        xmlPath = Path.GetFullPath(xmlPath);
        if (string.IsNullOrWhiteSpace(item.DeviceId) || item.DeviceId.Length > 200 || string.IsNullOrWhiteSpace(item.EventId) || item.EventId.Length > 200 ||
            item.LibraryId.Length != 16 || item.TrackId.Length != 16 ||
            !item.LibraryId.All(IsUpperHex) || !item.TrackId.All(IsUpperHex) ||
            (item.Kind != "completed_play" && item.Kind != "skip" && item.Kind != "unmark_play") ||
            !DateTimeOffset.TryParse(item.OccurredAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var occurred) || occurred.Offset != TimeSpan.Zero)
            throw new ArgumentException("Invalid RadioStudio listening event.");
        if (!File.Exists(xmlPath) || !IsOwnExport(xmlPath, item.LibraryId))
            throw new InvalidDataException("The selected XML is no longer an export of this WBTunes library.");
        var payload = JsonSerializer.Serialize(item);
        using var c = Open(); using var tx = c.BeginTransaction();
        using (var registration = c.CreateCommand())
        {
            registration.Transaction = tx;
            registration.CommandText = "SELECT count(*) FROM radiostudio_exports e JOIN settings s ON s.key='xml-library-id' AND s.value=e.library_id WHERE e.xml_path=$path COLLATE NOCASE AND e.library_id=$id";
            registration.Parameters.AddWithValue("$path", xmlPath); registration.Parameters.AddWithValue("$id", item.LibraryId);
            if (Convert.ToInt64(registration.ExecuteScalar()) != 1) throw new InvalidDataException("The XML is not registered to this WBTunes library. Re-export it from WBTunes.");
        }
        using (var existing = c.CreateCommand())
        {
            existing.Transaction = tx; existing.CommandText = "SELECT payload,result FROM radiostudio_receipts WHERE event_id=$id";
            existing.Parameters.AddWithValue("$id", item.EventId);
            using var reader = existing.ExecuteReader();
            if (reader.Read())
            {
                if (reader.GetString(0) != payload) throw new InvalidDataException("Listening event ID was reused with a different payload.");
                var previous = reader.GetString(1); reader.Close(); tx.Commit(); return previous;
            }
        }
        using (var update = c.CreateCommand())
        {
            update.Transaction = tx;
            // Marking a track unplayed withdraws one play: local plays first, then imported ones, never below zero. The last-played date is left as is.
            if (item.Kind == "unmark_play")
                update.CommandText = "UPDATE tracks SET local_plays=local_plays-CASE WHEN local_plays>0 THEN 1 ELSE 0 END, imported_plays=imported_plays-CASE WHEN local_plays<=0 AND imported_plays>0 THEN 1 ELSE 0 END WHERE id=(SELECT track_id FROM export_track_ids WHERE export_id=$track)";
            else
                update.CommandText = "UPDATE tracks SET local_plays=local_plays+$play, skip_count=skip_count+$skip, local_last_played=CASE WHEN julianday(local_last_played) IS NULL OR julianday(local_last_played) < julianday($when) THEN $when ELSE local_last_played END WHERE id=(SELECT track_id FROM export_track_ids WHERE export_id=$track)";
            update.Parameters.AddWithValue("$play", item.Kind == "completed_play" ? 1 : 0);
            update.Parameters.AddWithValue("$skip", item.Kind == "skip" ? 1 : 0);
            update.Parameters.AddWithValue("$when", occurred.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture));
            update.Parameters.AddWithValue("$track", item.TrackId);
            if (update.ExecuteNonQuery() != 1) throw new InvalidDataException("The listening event track is no longer in this WBTunes library.");
        }
        string result;
        using (var stats = c.CreateCommand())
        {
            stats.Transaction = tx; stats.CommandText = "SELECT imported_plays+local_plays,skip_count,local_last_played FROM tracks WHERE id=(SELECT track_id FROM export_track_ids WHERE export_id=$track)";
            stats.Parameters.AddWithValue("$track", item.TrackId); using var reader = stats.ExecuteReader(); reader.Read();
            result = JsonSerializer.Serialize(new { play_count = reader.GetInt64(0), skip_count = reader.GetInt64(1), last_played = reader.IsDBNull(2) ? null : reader.GetString(2) });
        }
        using (var receipt = c.CreateCommand())
        {
            receipt.Transaction = tx; receipt.CommandText = "INSERT INTO radiostudio_receipts(event_id,payload,result) VALUES($id,$payload,$result)";
            receipt.Parameters.AddWithValue("$id", item.EventId); receipt.Parameters.AddWithValue("$payload", payload); receipt.Parameters.AddWithValue("$result", result); receipt.ExecuteNonQuery();
        }
        tx.Commit(); return result;
    }

    private static bool IsUpperHex(char c) => (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F');
}
