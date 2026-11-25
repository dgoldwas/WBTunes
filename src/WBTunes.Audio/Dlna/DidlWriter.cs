using System.Globalization;
using System.Text;
using WBTunes.Core;

namespace WBTunes.Audio.Dlna;

/// <summary>Writes catalog objects as DIDL-Lite, the XML a Browse result carries.</summary>
public static class DidlWriter
{
    public const int ThumbnailSize = 160, LargeSize = 600;

    /// <param name="baseUrl">The server's address as this client reaches it, such as http://192.168.1.5:47825, with no trailing slash.</param>
    public static string Write(IEnumerable<DlnaObject> objects, string baseUrl)
    {
        var xml = new StringBuilder("<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\" xmlns:dlna=\"urn:schemas-dlna-org:metadata-1-0/\">");
        foreach (var item in objects)
        {
            if (item is DlnaContainer container) Container(xml, container, baseUrl);
            else if (item is DlnaItem track) Track(xml, track, baseUrl);
        }
        return xml.Append("</DIDL-Lite>").ToString();
    }

    public static string MediaUrl(string baseUrl, Track track) => $"{baseUrl}/dlna/media/{track.Id.ToString(CultureInfo.InvariantCulture)}{DlnaFormats.UrlExtension(track.Location)}";
    public static string ArtUrl(string baseUrl, long trackId, int size) => $"{baseUrl}/dlna/art/{trackId.ToString(CultureInfo.InvariantCulture)}-{size.ToString(CultureInfo.InvariantCulture)}.jpg";

    static void Container(StringBuilder xml, DlnaContainer c, string baseUrl)
    {
        xml.Append("<container id=\"").Append(Escape(c.Id)).Append("\" parentID=\"").Append(Escape(c.ParentId)).Append("\" restricted=\"1\" searchable=\"0\"");
        if (c.ChildCount is { } count) xml.Append(" childCount=\"").Append(count.ToString(CultureInfo.InvariantCulture)).Append('"');
        xml.Append('>');
        Element(xml, "dc:title", c.Title);
        if (c.Artist.Length > 0) { Element(xml, "upnp:artist", c.Artist); Element(xml, "dc:creator", c.Artist); }
        if (c.Genre.Length > 0) Element(xml, "upnp:genre", c.Genre);
        if (c.Year > 0) Element(xml, "dc:date", $"{c.Year.ToString("0000", CultureInfo.InvariantCulture)}-01-01");
        if (c.ArtTrackId is { } art) Artwork(xml, baseUrl, art);
        Element(xml, "upnp:class", c.Class);
        xml.Append("</container>");
    }

    static void Track(StringBuilder xml, DlnaItem item, string baseUrl)
    {
        var t = item.Track;
        xml.Append("<item id=\"").Append(Escape(item.Id)).Append("\" parentID=\"").Append(Escape(item.ParentId)).Append("\" restricted=\"1\">");
        Element(xml, "dc:title", t.Title.Trim().Length > 0 ? t.Title : Path.GetFileNameWithoutExtension(t.Location));
        if (t.Artist.Length > 0) { Element(xml, "dc:creator", t.Artist); Element(xml, "upnp:artist", t.Artist); }
        if (t.AlbumArtist.Length > 0) xml.Append("<upnp:artist role=\"AlbumArtist\">").Append(Escape(t.AlbumArtist)).Append("</upnp:artist>");
        if (t.Album.Length > 0) Element(xml, "upnp:album", t.Album);
        if (t.Genre.Length > 0) Element(xml, "upnp:genre", t.Genre);
        if (t.Composer.Length > 0) xml.Append("<upnp:author role=\"Composer\">").Append(Escape(t.Composer)).Append("</upnp:author>");
        if (t.TrackNumber > 0) Element(xml, "upnp:originalTrackNumber", t.TrackNumber.ToString(CultureInfo.InvariantCulture));
        if (t.DiscNumber > 0) Element(xml, "upnp:originalDiscNumber", t.DiscNumber.ToString(CultureInfo.InvariantCulture));
        if (t.Year > 0) Element(xml, "dc:date", $"{t.Year.ToString("0000", CultureInfo.InvariantCulture)}-01-01");
        Artwork(xml, baseUrl, item.ArtTrackId);
        Element(xml, "upnp:class", "object.item.audioItem.musicTrack");
        xml.Append("<res protocolInfo=\"").Append(Escape(DlnaFormats.ProtocolInfo(t.Location))).Append('"');
        if (t.FileSizeBytes > 0) xml.Append(" size=\"").Append(t.FileSizeBytes.ToString(CultureInfo.InvariantCulture)).Append('"');
        if (t.DurationMs > 0) xml.Append(" duration=\"").Append(Duration(t.DurationMs)).Append('"');
        // UPnP gives bitrate in bytes per second.
        if (t.BitRateKbps > 0) xml.Append(" bitrate=\"").Append((t.BitRateKbps * 1000L / 8).ToString(CultureInfo.InvariantCulture)).Append('"');
        if (t.SampleRate > 0) xml.Append(" sampleFrequency=\"").Append(t.SampleRate.ToString(CultureInfo.InvariantCulture)).Append('"');
        xml.Append('>').Append(Escape(MediaUrl(baseUrl, t))).Append("</res>");
        xml.Append("</item>");
    }

    /// <summary>The large cover first, since Kodi and VLC show the first one, then the DLNA thumbnail.</summary>
    static void Artwork(StringBuilder xml, string baseUrl, long trackId)
    {
        xml.Append("<upnp:albumArtURI dlna:profileID=\"JPEG_MED\">").Append(Escape(ArtUrl(baseUrl, trackId, LargeSize))).Append("</upnp:albumArtURI>");
        xml.Append("<upnp:albumArtURI dlna:profileID=\"JPEG_TN\">").Append(Escape(ArtUrl(baseUrl, trackId, ThumbnailSize))).Append("</upnp:albumArtURI>");
    }

    /// <summary>H:MM:SS.mmm, as res@duration takes it.</summary>
    public static string Duration(long milliseconds)
    {
        var time = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        return $"{((long)time.TotalHours).ToString(CultureInfo.InvariantCulture)}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}";
    }

    static void Element(StringBuilder xml, string name, string text) => xml.Append('<').Append(name).Append('>').Append(Escape(text)).Append("</").Append(name).Append('>');

    /// <summary>Escapes text for XML and drops characters XML can't hold at all: control characters, unpaired surrogates, U+FFFE and U+FFFF.</summary>
    public static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length + 8);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { escaped.Append(c).Append(text[i + 1]); i++; }
                continue;
            }
            if (char.IsLowSurrogate(c) || c < 0x20 && c is not '\t' and not '\n' and not '\r' || c is '￾' or '￿') continue;
            switch (c)
            {
                case '&': escaped.Append("&amp;"); break;
                case '<': escaped.Append("&lt;"); break;
                case '>': escaped.Append("&gt;"); break;
                case '"': escaped.Append("&quot;"); break;
                case '\'': escaped.Append("&apos;"); break;
                default: escaped.Append(c); break;
            }
        }
        return escaped.ToString();
    }
}
