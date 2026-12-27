using System.Security.Cryptography;
using WBTunes.Core;

namespace WBTunes.Audio;

public sealed record SharedImportResult(long LocalTrackId, bool AlreadyImported, bool Overwritten = false, bool SkippedPlaylist = false);
/// <summary>What to do with a remote track that is already in the local library.</summary>
public enum SharedDuplicateAction { KeepExisting, Overwrite, AddCopy }

/// <summary>Copies one paired remote track into the local library; remote files are never changed.</summary>
public sealed class HomeShareImportService(LibraryStore store, HomeShareClient client, ShareTicket ticket, string mediaRoot, string stagingRoot, string journals)
{
    static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".mp2", ".m4a", ".m4b", ".aac", ".wav", ".aif", ".aiff", ".flac", ".alac", ".ogg", ".opus", ".wma", ".ape", ".wv", ".mpc", ".mka", ".ac3" };
    public static bool SupportsExtension(string extension) => Extensions.Contains(extension);

    public async Task<SharedImportResult> ImportAsync(SharedTrack item, long? playlistId = null, CancellationToken cancellationToken = default,
        SharedDuplicateAction duplicates = SharedDuplicateAction.KeepExisting, IProgress<(long Bytes, long Total)>? progress = null)
    {
        long? existing = store.FindExistingSharedTracks(ticket.LibraryId, new[] { (item.Id, item.Metadata) }).TryGetValue(item.Id, out var match) ? match : null;
        if (existing.HasValue && duplicates == SharedDuplicateAction.KeepExisting)
        {
            var skipped = playlistId.HasValue && store.AddNewTracksToPlaylist(playlistId.Value, new[] { existing.Value }).Skipped > 0;
            return new(existing.Value, true, SkippedPlaylist: skipped);
        }
        var overwriting = existing.HasValue && duplicates == SharedDuplicateAction.Overwrite ? store.GetTrack(existing.Value) : null;
        var oldLocation = overwriting?.Location ?? "";
        // The file is replaced where it is unless the new one needs another extension or another track shares that path.
        var inPlace = oldLocation.Length > 0 && string.Equals(Path.GetExtension(oldLocation), item.Extension, StringComparison.OrdinalIgnoreCase) && !store.HasOtherTrackAtLocation(oldLocation, new[] { existing!.Value });
        if (!inPlace && string.IsNullOrWhiteSpace(mediaRoot)) throw new InvalidOperationException("Choose a managed music folder in Preferences.");
        if (!SupportsExtension(item.Extension)) throw new InvalidDataException("The shared track has an unsupported audio type.");
        Directory.CreateDirectory(stagingRoot);
        var temp = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N") + item.Extension.ToLowerInvariant());
        try
        {
            await client.DownloadAsync(item, temp, cancellationToken, progress).ConfigureAwait(false);
            var t = System.Text.Json.JsonSerializer.Deserialize<Track>(System.Text.Json.JsonSerializer.Serialize(item.Metadata))!;
            string location;
            if (inPlace) { await ReplaceFileAsync(temp, oldLocation, cancellationToken).ConfigureAwait(false); location = oldLocation; }
            else
            {
                var plan = new FileOrganizer().Preview(new[] { new OrganizeTrack(item.Id, temp, t.Title, t.Artist, t.Album, t.AlbumArtist, t.TrackNumber, t.DiscNumber, t.Compilation) }, mediaRoot);
                location = (await new FileOrganizer().ApplyAsync(plan, journals, cancellationToken).ConfigureAwait(false))[item.Id];
            }
            if (overwriting != null)
            {
                store.OverwriteSharedTrack(ticket.LibraryId, item.Id, overwriting.Id, t, location);
                var skipped = playlistId.HasValue && store.AddNewTracksToPlaylist(playlistId.Value, new[] { overwriting.Id }).Skipped > 0;
                if (!inPlace) RemoveReplacedFile(oldLocation, overwriting.Id);
                return new(overwriting.Id, false, true, skipped);
            }
            t.Id = 0; t.PersistentId = ""; t.Location = location; t.SourceLocation = t.Location;
            var localId = existing.HasValue ? store.AddSharedTrackCopy(ticket.LibraryId, item.Id, t) : store.AddSharedTrack(ticket.LibraryId, item.Id, t);
            if (playlistId.HasValue) store.AddNewTracksToPlaylist(playlistId.Value, new[] { localId });
            return new(localId, false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    /// <summary>The original stays intact until a verified copy of the new file is ready beside it.</summary>
    static async Task ReplaceFileAsync(string source, string destination, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var partial = destination + ".wbtunes-" + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true))
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
            {
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false); output.Flush(flushToDisk: true);
            }
            if (!(await HashAsync(source, cancellationToken).ConfigureAwait(false)).SequenceEqual(await HashAsync(partial, cancellationToken).ConfigureAwait(false)))
                throw new IOException("The copied file failed verification; the existing file is unchanged.");
            File.Move(partial, destination, overwrite: true);
        }
        finally { if (File.Exists(partial)) File.Delete(partial); }
    }
    static async Task<byte[]> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
        return await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
    }
    void RemoveReplacedFile(string path, long trackId)
    {
        if (path.Length == 0 || !File.Exists(path) || store.HasOtherTrackAtLocation(path, new[] { trackId })) return;
        try { File.Delete(path); EmptyManagedFolders.RemoveForDeletedFile(mediaRoot, path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new IOException($"The track was overwritten, but the old file remains at {path}: {ex.Message}", ex); }
    }
}
