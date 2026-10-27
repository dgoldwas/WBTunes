using WBTunes.Core;

namespace WBTunes.Audio;

public sealed record SharedImportResult(long LocalTrackId, bool AlreadyImported);

/// <summary>Copies one paired remote track into the local library; remote files are never changed.</summary>
public sealed class HomeShareImportService(LibraryStore store, HomeShareClient client, ShareTicket ticket, string mediaRoot, string stagingRoot, string journals)
{
    static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".mp2", ".m4a", ".m4b", ".aac", ".wav", ".aif", ".aiff", ".flac", ".alac", ".ogg", ".opus", ".wma", ".ape", ".wv", ".mpc", ".mka", ".ac3" };
    public async Task<SharedImportResult> ImportAsync(SharedTrack item, long? playlistId = null, CancellationToken cancellationToken = default)
    {
        var existing = store.FindSharedTrackId(ticket.LibraryId, item.Id);
        if (existing.HasValue)
        {
            if (playlistId.HasValue) store.AddToPlaylist(playlistId.Value, new[] { existing.Value });
            return new(existing.Value, true);
        }
        if (string.IsNullOrWhiteSpace(mediaRoot)) throw new InvalidOperationException("Choose a managed music folder in Preferences.");
        if (!Extensions.Contains(item.Extension)) throw new InvalidDataException("The shared track has an unsupported audio type.");
        Directory.CreateDirectory(stagingRoot);
        var temp = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N") + item.Extension.ToLowerInvariant());
        try
        {
            await client.DownloadAsync(item, temp, cancellationToken).ConfigureAwait(false);
            var t = System.Text.Json.JsonSerializer.Deserialize<Track>(System.Text.Json.JsonSerializer.Serialize(item.Metadata))!;
            var plan = new FileOrganizer().Preview(new[] { new OrganizeTrack(item.Id, temp, t.Title, t.Artist, t.Album, t.AlbumArtist, t.TrackNumber, t.DiscNumber, t.Compilation) }, mediaRoot);
            var paths = await new FileOrganizer().ApplyAsync(plan, journals, cancellationToken).ConfigureAwait(false);
            t.Id = 0; t.PersistentId = ""; t.Location = paths[item.Id]; t.SourceLocation = t.Location;
            var localId = store.AddSharedTrack(ticket.LibraryId, item.Id, t);
            if (playlistId.HasValue) store.AddToPlaylist(playlistId.Value, new[] { localId });
            return new(localId, false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
