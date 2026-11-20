using System.IO.Compression;
using WBTunes.Core;

namespace WBTunes.Audio;

/// <summary>A song's file and the name it is given inside a share zip; names always use / between folders.</summary>
public sealed record ShareZipEntry(string Source, string Name);

/// <summary>Builds the zip a share offers for download: one folder named after the album or selection, holding the audio files.</summary>
public static class ShareZip
{
    /// <summary>"Album artist - Album" when every song is from one album, "Artist - Title" for one song, otherwise a dated name.</summary>
    public static string Name(IReadOnlyList<Track> tracks, DateTime now)
    {
        if (tracks.Count == 1) return Clean($"{tracks[0].Artist} - {tracks[0].Title}");
        var albums = tracks.Select(t => (t.Album, Owner: Owner(t))).Distinct().ToArray();
        if (albums.Length == 1 && !string.IsNullOrWhiteSpace(albums[0].Album)) return Clean(string.IsNullOrWhiteSpace(albums[0].Owner) ? albums[0].Album : $"{albums[0].Owner} - {albums[0].Album}");
        return $"WBTunes share {now:yyyy-MM-dd HHmm}";
    }
    static string Owner(Track t) => !string.IsNullOrWhiteSpace(t.AlbumArtist) ? t.AlbumArtist : t.Compilation ? "Various Artists" : t.Artist;

    /// <summary>An album's songs are named "01 Title" (with the disc first on a multi-disc album) in album order; a mixed selection keeps its order as "01 Artist - Title".</summary>
    public static IReadOnlyList<ShareZipEntry> Entries(IReadOnlyList<Track> tracks, string folder)
    {
        var oneAlbum = tracks.Select(t => (t.Album, Owner: Owner(t))).Distinct().Count() == 1 && tracks.Count > 1;
        var ordered = oneAlbum ? tracks.OrderBy(t => t.DiscNumber).ThenBy(t => t.TrackNumber).ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ToList() : tracks.ToList();
        var multiDisc = ordered.Select(t => t.DiscNumber).Distinct().Count() > 1;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<ShareZipEntry>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var t = ordered[i]; var extension = Path.GetExtension(t.Location);
            var title = string.IsNullOrWhiteSpace(t.Title) ? Path.GetFileNameWithoutExtension(t.Location) : t.Title;
            var stem = !oneAlbum ? $"{i + 1:00} {(string.IsNullOrWhiteSpace(t.Artist) ? "" : t.Artist + " - ")}{title}"
                : t.TrackNumber > 0 ? $"{(multiDisc && t.DiscNumber > 0 ? t.DiscNumber + "-" : "")}{t.TrackNumber:00} {title}" : title;
            stem = Clean(stem); var name = stem + extension;
            for (var n = 2; !used.Add(name); n++) name = $"{stem} ({n}){extension}";
            entries.Add(new ShareZipEntry(t.Location, Clean(folder) + "/" + name));
        }
        return entries;
    }

    /// <summary>Removes characters Windows and zip tools reject in a file name, and the trailing dots and spaces Windows drops.</summary>
    public static string Clean(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) || c == '/' || c == '\\' ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        if (cleaned.Length > 120) cleaned = cleaned[..120].TrimEnd('.', ' ');
        return cleaned.Length == 0 ? "Untitled" : cleaned;
    }

    // Uncompressed PCM shrinks; everything else is already compressed, so it is stored as is.
    static readonly HashSet<string> Compressible = new(StringComparer.OrdinalIgnoreCase) { ".wav", ".aif", ".aiff", ".aifc" };

    /// <summary>Writes the zip, reporting bytes of audio read so far.</summary>
    public static void Write(string zipPath, IReadOnlyList<ShareZipEntry> entries, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        using var output = new FileStream(zipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create);
        var buffer = new byte[1 << 20]; long done = 0;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = zip.CreateEntry(entry.Name.Replace('\\', '/'), Compressible.Contains(Path.GetExtension(entry.Source)) ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
            item.LastWriteTime = File.GetLastWriteTime(entry.Source);
            using var source = new FileStream(entry.Source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
            using var target = item.Open();
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                target.Write(buffer, 0, read); done += read; progress?.Report(done);
            }
        }
    }
}
