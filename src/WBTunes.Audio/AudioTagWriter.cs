namespace WBTunes.Audio;

public sealed record AudioTagMetadata(string Title, string Artist, string AlbumArtist, string Album, string Genre, string Composer, string Grouping, int TrackNumber, int DiscNumber, int Year, string Comments, bool Compilation, string SortTitle, string SortArtist, string SortAlbum, string SortAlbumArtist, string SortComposer, int TrackCount = 0, int DiscCount = 0);

/// <summary>Writes common, portable music tags directly into supported audio files.</summary>
public static class AudioTagWriter
{
    public static byte[]? ReadArtwork(string path)
    {
        using var file = TagLib.File.Create(path);
        return FrontCover(file);
    }

    // Spectrum only needs the picture. Skip reading stream properties during bulk indexing.
    public static byte[]? ReadCoverOnly(string path)
    {
        using var file = TagLib.File.Create(path, TagLib.ReadStyle.None);
        return FrontCover(file);
    }

    static byte[]? FrontCover(TagLib.File file)
    {
        var picture = file.Tag.Pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? file.Tag.Pictures.FirstOrDefault();
        return picture?.Data?.Data;
    }

    /// <summary>The cover <see cref="ReadArtwork"/> shows, with its place among the file's pictures, its content hash and its pixel size; null when there is none.
    /// Audio properties aren't read, so this is quicker than opening the file for playback details.</summary>
    public static EmbeddedArtwork? ReadArtworkDetails(string path)
    {
        using var file = TagLib.File.Create(path, TagLib.ReadStyle.None);
        var pictures = file.Tag.Pictures;
        var index = CoverIndex(pictures);
        if (index < 0 || pictures[index].Data?.Data is not { Length: > 0 } data) return null;
        return new EmbeddedArtwork(index, data, HashPicture(data), ImageHeader.Read(data));
    }

    /// <summary>The front cover's place among <paramref name="pictures"/>, or else the first picture's; -1 when there are none.</summary>
    static int CoverIndex(TagLib.IPicture[] pictures)
    {
        var front = Array.FindIndex(pictures, p => p.Type == TagLib.PictureType.FrontCover);
        return front >= 0 ? front : pictures.Length > 0 ? 0 : -1;
    }

    public static string HashPicture(byte[] data) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data), 0, 16);

    /// <summary>
    /// Puts <paramref name="image"/> in place of the file's cover, keeping its picture type, description and place, and every other picture.
    /// The change is made to a copy beside the file and checked before the copy replaces it, so a failure leaves the original untouched.
    /// Throws <see cref="InvalidDataException"/> when the cover is no longer the one with <paramref name="expectedHash"/>.
    /// </summary>
    public static void ReplaceArtwork(string path, string expectedHash, byte[] image) =>
        SaveCheckedCover(path, expectedHash, image);

    public const int MissingCoverLimit = 800;

    public static void AddMissingArtwork(string path, byte[] image)
    {
        if (ImageHeader.Read(image) is not { Width: > 0 and <= MissingCoverLimit, Height: > 0 and <= MissingCoverLimit })
            throw new InvalidDataException("Choose artwork up to 800 x 800 pixels.");
        SaveCheckedCover(path, null, image);
    }

    static void SaveCheckedCover(string path, string? expectedHash, byte[] image)
    {
        try { SwapInCheckedCover(path, expectedHash, image); }
        catch (IOException ex) when (HeldFile.IsHeld(ex)) { throw HeldFile.InUse(path, ex); }
    }

    static void SwapInCheckedCover(string path, string? expectedHash, byte[] image)
    {
        var full = Path.GetFullPath(path);
        // TagLib picks the format from the extension, so the copy keeps it.
        var stem = Path.Combine(Path.GetDirectoryName(full)!, $"~wbtunes-artwork-{Guid.NewGuid():N}");
        var temporary = stem + Path.GetExtension(full);
        var compacted = stem + "-compact" + Path.GetExtension(full);
        var attributes = File.GetAttributes(full); var created = File.GetCreationTimeUtc(full);
        if ((attributes & FileAttributes.ReadOnly) != 0) throw new IOException("The file is read-only; it was left as it was.");
        try
        {
            HeldFile.WaitOut(() => File.Copy(full, temporary, overwrite: true));
            HeldFile.WaitOut(() => File.SetAttributes(temporary, FileAttributes.Normal));
            int count;
            TimeSpan duration;
            using (var original = HeldFile.WaitOut(() => TagLib.File.Create(full, TagLib.ReadStyle.Average))) duration = original.Properties?.Duration ?? TimeSpan.Zero;
            using (var opened = new OpenAudio(temporary))
            using (var file = TagLib.File.Create(opened, null, TagLib.ReadStyle.None))
            {
                var pictures = file.Tag.Pictures.ToArray();
                var index = CoverIndex(pictures);
                if (expectedHash == null)
                {
                    if (pictures.Length != 0) throw new InvalidDataException("This song already has artwork.");
                    pictures = [new TagLib.Picture(new TagLib.ByteVector(image)) { Type = TagLib.PictureType.FrontCover, MimeType = DetectMime(image) }];
                }
                else
                {
                    if (index < 0 || pictures[index].Data?.Data is not { } data || HashPicture(data) != expectedHash)
                        throw new InvalidDataException("The cover changed since the scan; scan again.");
                    var old = pictures[index];
                    pictures[index] = new TagLib.Picture(new TagLib.ByteVector(image)) { Type = old.Type, Description = old.Description, MimeType = DetectMime(image) };
                }
                file.Tag.Pictures = pictures; count = pictures.Length;
                file.Save();
            }
            // TagLib keeps the old tag's size as padding; take it out so the file actually gets smaller.
            var result = expectedHash != null && HeldFile.WaitOut(() => TagCompactor.Compact(temporary, compacted)) ? compacted : temporary;
            using (var check = HeldFile.WaitOut(() => TagLib.File.Create(result, TagLib.ReadStyle.Average)))
            {
                var pictures = check.Tag.Pictures;
                var index = CoverIndex(pictures);
                if (pictures.Length != count || index < 0 || pictures[index].Data?.Data is not { } written || !written.AsSpan().SequenceEqual(image))
                    throw new InvalidDataException("The new cover did not survive verification; the file was left as it was.");
                if (Math.Abs(((check.Properties?.Duration ?? TimeSpan.Zero) - duration).TotalMilliseconds) > 50)
                    throw new InvalidDataException("The audio did not survive verification; the file was left as it was.");
            }
            HeldFile.WaitOut(() =>
            {
                try { File.Replace(result, full, null); }
                catch (IOException ex) when (!HeldFile.IsHeld(ex))
                {
                    // Some network shares can't replace in place; the new file then takes on the original's creation time and attributes itself.
                    File.SetCreationTimeUtc(result, created);
                    File.SetAttributes(result, attributes);
                    File.Move(result, full, overwrite: true);
                }
            });
        }
        finally
        {
            // Windows can take the original away and then fail to put the new file in its place; the checked copy is then the only one left.
            if (File.Exists(full))
                foreach (var leftover in new[] { temporary, compacted })
                    try { if (File.Exists(leftover)) HeldFile.WaitOut(() => { File.SetAttributes(leftover, FileAttributes.Normal); File.Delete(leftover); }); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Opens the audio file once, for this program alone, and keeps it until the tag is written. All waiting for another program happens
    /// before that: no byte changes until the file is ours, and nobody can take it halfway through.
    /// </summary>
    sealed class OpenAudio(string path) : TagLib.File.IFileAbstraction, IDisposable
    {
        readonly FileStream stream = Open(path);
        public string Name => path;
        public Stream ReadStream => FromStart();
        public Stream WriteStream => FromStart();
        // TagLib closes its stream between reading and writing; this one stays open until Dispose.
        public void CloseStream(Stream closing) => closing.Flush();
        public void Dispose() => stream.Dispose();
        Stream FromStart() { stream.Position = 0; return stream; }
        static FileStream Open(string path)
        {
            FileStream Exclusive() => new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            // Waiting doesn't help a read-only file.
            return (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0 ? Exclusive() : HeldFile.WaitOut(Exclusive);
        }
    }

    /// <exception cref="IOException">Another program kept the file; it was left as it was.</exception>
    static void Write(string path, Action<TagLib.File> change)
    {
        OpenAudio opened;
        try { opened = new OpenAudio(path); }
        catch (IOException ex) when (HeldFile.IsHeld(ex)) { throw HeldFile.InUse(path, ex); }
        using (opened)
        using (var file = TagLib.File.Create(opened, null, TagLib.ReadStyle.Average)) { change(file); file.Save(); }
    }

    public static string ReadLyrics(string path)
    {
        using var file = TagLib.File.Create(path);
        return file.Tag.Lyrics ?? "";
    }

    public static void WriteLyrics(string path, string lyrics)
    {
        Write(path, file => file.Tag.Lyrics = lyrics);
    }

    public static void WriteArtwork(string path, byte[]? image) => Write(path, file =>
    {
        if (image == null) { file.Tag.Pictures = Array.Empty<TagLib.IPicture>(); }
        else
        {
            var picture = new TagLib.Picture(new TagLib.ByteVector(image)) { Type = TagLib.PictureType.FrontCover, MimeType = DetectMime(image), Description = "Front cover" };
            // The new cover takes the place of the one shown. MP4 keeps no picture types, so appending there left the old cover first, and still shown.
            var pictures = file.Tag.Pictures;
            var index = CoverIndex(pictures);
            file.Tag.Pictures = index < 0 ? new TagLib.IPicture[] { picture }
                : pictures.Select((p, i) => i == index ? picture : p).Where((p, i) => i == index || p.Type != TagLib.PictureType.FrontCover).ToArray();
        }
    });

    public static void WriteMetadata(string path, AudioTagMetadata track, IReadOnlySet<string> changedFields)
    {
        if (!changedFields.Overlaps(new[] { "Title", "Artist", "AlbumArtist", "Album", "Genre", "Composer", "Grouping", "TrackNumber", "TrackCount", "DiscNumber", "DiscCount", "Year", "Comments", "Compilation", "SortTitle", "SortArtist", "SortAlbum", "SortAlbumArtist", "SortComposer" })) return;
        Write(path, file => SetMetadata(file.Tag, track, changedFields));
    }

    static void SetMetadata(TagLib.Tag tag, AudioTagMetadata track, IReadOnlySet<string> changedFields)
    {
        if (changedFields.Contains("Title")) tag.Title = track.Title;
        if (changedFields.Contains("Artist")) tag.Performers = NonEmpty(track.Artist);
        if (changedFields.Contains("AlbumArtist")) tag.AlbumArtists = NonEmpty(track.AlbumArtist);
        if (changedFields.Contains("Album")) tag.Album = track.Album;
        if (changedFields.Contains("Genre")) tag.Genres = NonEmpty(track.Genre);
        if (changedFields.Contains("Composer")) tag.Composers = NonEmpty(track.Composer);
        if (changedFields.Contains("Grouping")) tag.Grouping = track.Grouping;
        if (changedFields.Contains("TrackNumber")) tag.Track = (uint)Math.Max(0, track.TrackNumber);
        if (changedFields.Contains("TrackCount")) tag.TrackCount = (uint)Math.Max(0, track.TrackCount);
        if (changedFields.Contains("DiscNumber")) tag.Disc = (uint)Math.Max(0, track.DiscNumber);
        if (changedFields.Contains("DiscCount")) tag.DiscCount = (uint)Math.Max(0, track.DiscCount);
        if (changedFields.Contains("Year")) tag.Year = (uint)Math.Max(0, track.Year);
        if (changedFields.Contains("Comments")) tag.Comment = track.Comments;
        if (changedFields.Contains("Compilation"))
        {
            switch (tag)
            {
                case TagLib.Id3v2.Tag id3: id3.IsCompilation = track.Compilation; break;
                case TagLib.Mpeg4.AppleTag m4a: m4a.IsCompilation = track.Compilation; break;
                case TagLib.Ogg.XiphComment xiph: xiph.IsCompilation = track.Compilation; break;
            }
        }
        if (changedFields.Contains("SortTitle")) tag.TitleSort = track.SortTitle;
        if (changedFields.Contains("SortArtist")) tag.PerformersSort = NonEmpty(track.SortArtist);
        if (changedFields.Contains("SortAlbum")) tag.AlbumSort = track.SortAlbum;
        if (changedFields.Contains("SortAlbumArtist")) tag.AlbumArtistsSort = NonEmpty(track.SortAlbumArtist);
        if (changedFields.Contains("SortComposer")) tag.ComposersSort = NonEmpty(track.SortComposer);
    }

    static string[] NonEmpty(string value) => string.IsNullOrWhiteSpace(value) ? Array.Empty<string>() : new[] { value };
    static string DetectMime(byte[] image)
    {
        if (image.Length >= 8 && image[0] == 0x89 && image[1] == 0x50 && image[2] == 0x4e && image[3] == 0x47) return "image/png";
        if (image.Length >= 3 && image[0] == 0xff && image[1] == 0xd8 && image[2] == 0xff) return "image/jpeg";
        if (image.Length >= 6 && System.Text.Encoding.ASCII.GetString(image, 0, 3) == "GIF") return "image/gif";
        if (image.Length >= 12 && System.Text.Encoding.ASCII.GetString(image, 0, 2) == "BM") return "image/bmp";
        if (image.Length >= 12 && System.Text.Encoding.ASCII.GetString(image, 0, 4) == "RIFF" && System.Text.Encoding.ASCII.GetString(image, 8, 4) == "WEBP") return "image/webp";
        throw new InvalidDataException("The artwork image format is not supported.");
    }
}
