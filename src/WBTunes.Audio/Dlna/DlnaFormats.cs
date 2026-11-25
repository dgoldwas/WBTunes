namespace WBTunes.Audio.Dlna;

/// <summary>The MIME type and DLNA protocol info for each audio format WBTunes serves. Files go out in their own format; nothing is converted.</summary>
public static class DlnaFormats
{
    /// <summary>Byte seeking is supported (OP=01); the flags say streaming transfer, background transfer, connection stalling and DLNA 1.5.</summary>
    const string Operations = "DLNA.ORG_OP=01;DLNA.ORG_CI=0;DLNA.ORG_FLAGS=01700000000000000000000000000000";

    static readonly Dictionary<string, (string Mime, string? Profile)> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp3"] = ("audio/mpeg", "MP3"),
        [".mp2"] = ("audio/mpeg", null),
        [".m4a"] = ("audio/mp4", null),
        [".m4b"] = ("audio/mp4", null),
        [".mp4"] = ("audio/mp4", null),
        [".aac"] = ("audio/vnd.dlna.adts", null),
        [".flac"] = ("audio/flac", null),
        [".wav"] = ("audio/wav", null),
        [".aif"] = ("audio/aiff", null),
        [".aiff"] = ("audio/aiff", null),
        [".aifc"] = ("audio/aiff", null),
        [".wma"] = ("audio/x-ms-wma", null),
        [".ogg"] = ("audio/ogg", null),
        [".oga"] = ("audio/ogg", null),
        [".opus"] = ("audio/ogg", null),
        [".ape"] = ("audio/x-ape", null),
        [".wv"] = ("audio/x-wavpack", null),
        [".mpc"] = ("audio/x-musepack", null),
        [".mka"] = ("audio/x-matroska", null),
        [".ac3"] = ("audio/ac3", null),
        [".dsf"] = ("audio/x-dsf", null),
        [".dff"] = ("audio/x-dff", null),
    };

    /// <summary>The MIME type for a file, by its extension; unknown audio is sent as application/octet-stream.</summary>
    public static string MimeType(string path) => ByExtension.TryGetValue(Path.GetExtension(path), out var format) ? format.Mime : "application/octet-stream";

    /// <summary>The fourth field of protocolInfo, also sent as contentFeatures.dlna.org.</summary>
    public static string ContentFeatures(string path) =>
        (ByExtension.TryGetValue(Path.GetExtension(path), out var format) && format.Profile != null ? $"DLNA.ORG_PN={format.Profile};" : "") + Operations;

    public static string ProtocolInfo(string path) => $"http-get:*:{MimeType(path)}:{ContentFeatures(path)}";

    /// <summary>Every protocolInfo the server can offer, for ConnectionManager's GetProtocolInfo.</summary>
    public static string SourceProtocolInfo() => string.Join(",", ByExtension.Keys.Select(extension => ProtocolInfo("x" + extension)).Distinct()
        .Append("http-get:*:image/jpeg:DLNA.ORG_PN=JPEG_TN").Append("http-get:*:image/jpeg:DLNA.ORG_PN=JPEG_MED"));

    /// <summary>The extension a media URL carries, so clients that judge by the URL see the right one.</summary>
    public static string UrlExtension(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension.Length is > 1 and <= 6 && extension.Skip(1).All(char.IsAsciiLetterOrDigit) ? extension : ".bin";
    }
}
