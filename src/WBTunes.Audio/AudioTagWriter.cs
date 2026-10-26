namespace WBTunes.Audio;

public sealed record AudioTagMetadata(string Title, string Artist, string AlbumArtist, string Album, string Genre, string Composer, string Grouping, int TrackNumber, int DiscNumber, int Year, string Comments, bool Compilation, string SortTitle, string SortArtist, string SortAlbum, string SortAlbumArtist, string SortComposer, int TrackCount = 0, int DiscCount = 0);

/// <summary>Writes common, portable music tags directly into supported audio files.</summary>
public static class AudioTagWriter
{
    public static byte[]? ReadArtwork(string path)
    {
        using var file = TagLib.File.Create(path);
        var picture = file.Tag.Pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? file.Tag.Pictures.FirstOrDefault();
        return picture?.Data?.Data;
    }

    public static string ReadLyrics(string path)
    {
        using var file = TagLib.File.Create(path);
        return file.Tag.Lyrics ?? "";
    }

    public static void WriteLyrics(string path, string lyrics)
    {
        using var file = TagLib.File.Create(path);
        file.Tag.Lyrics = lyrics;
        file.Save();
    }

    public static void WriteArtwork(string path, byte[]? image)
    {
        using var file = TagLib.File.Create(path);
        if (image == null) { file.Tag.Pictures = Array.Empty<TagLib.IPicture>(); }
        else
        {
            var picture = new TagLib.Picture(new TagLib.ByteVector(image)) { Type = TagLib.PictureType.FrontCover, MimeType = DetectMime(image), Description = "Front cover" };
            file.Tag.Pictures = file.Tag.Pictures.Where(p => p.Type != TagLib.PictureType.FrontCover).Append(picture).ToArray();
        }
        file.Save();
    }

    public static void WriteMetadata(string path, AudioTagMetadata track, IReadOnlySet<string> changedFields)
    {
        if (!changedFields.Overlaps(new[] { "Title", "Artist", "AlbumArtist", "Album", "Genre", "Composer", "Grouping", "TrackNumber", "TrackCount", "DiscNumber", "DiscCount", "Year", "Comments", "Compilation", "SortTitle", "SortArtist", "SortAlbum", "SortAlbumArtist", "SortComposer" })) return;
        using var file = TagLib.File.Create(path);
        var tag = file.Tag;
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
        file.Save();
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
