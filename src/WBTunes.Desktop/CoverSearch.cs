using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WBTunes.Desktop;

internal static class CoverSearch
{
    internal sealed record Match(string Caption, string Url);
    internal sealed record Results(byte[] Image, Match[] Choices);

    static readonly HttpClient client = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 8 * 1024 * 1024 };
    static readonly SemaphoreSlim searches = new(1);
    static long nextSearch;

    static CoverSearch()
    {
        var version = typeof(CoverSearch).Assembly.GetName().Version;
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"WBTunes/{version} (https://github.com/dgoldwas/WBTunes)");
    }

    static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    static string Words(string text) => Regex.Replace(text, @"[^\p{L}\p{N}]+", " ").Trim();

    internal static async Task<Results> FindAsync(string album, string artist, CancellationToken token,
        Func<string, CancellationToken, Task<byte[]>>? fetch = null)
    {
        fetch ??= client.GetByteArrayAsync;
        var parts = artist.Split(',', StringSplitOptions.TrimEntries);
        var name = parts is [string last, string first] && last.Length > 0 && first.Length > 0 ? $"{first} {last}" : artist;
        var title = Regex.Replace(album, @"\bseries(?=\s+\d+\b)", "Season", RegexOptions.IgnoreCase);
        bool unavailable = false;
        foreach (var archive in new[] { true, false })
        {
            try
            {
                var matches = archive
                    ? await ArchiveAsync(album, artist, name, fetch, token)
                    : await AppleAsync(title, name, fetch, token);
                for (int i = 0; i < matches.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var image = await fetch(matches[i].Url, token);
                        if (WBTunes.Audio.ImageHeader.Read(image) == null) continue;
                        return new Results(image, matches[i..]);
                    }
                    catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException
                or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                token.ThrowIfCancellationRequested();
                unavailable = true;
            }
        }
        throw new InvalidDataException(unavailable
            ? "An artwork service is temporarily unavailable. Try again later or choose a local image."
            : "No matching cover found. Try a local image.");
    }

    internal static Task<byte[]> DownloadAsync(Match match, CancellationToken token) =>
        client.GetByteArrayAsync(match.Url, token);

    static async Task<Match[]> ArchiveAsync(string album, string artist, string name,
        Func<string, CancellationToken, Task<byte[]>> fetch, CancellationToken token)
    {
        var query = "releasegroup:" + Quote(album);
        if (name != artist) query += $" AND (artist:{Quote(name)} OR artist:{Quote(artist)})";
        else if (artist.Length > 0) query += " AND artist:" + Quote(artist);
        var url = "https://musicbrainz.org/ws/2/release-group/?fmt=json&limit=5&query=" + Uri.EscapeDataString(query);
        byte[] data;
        await searches.WaitAsync(token);
        try
        {
            var delay = nextSearch - Environment.TickCount64;
            if (delay > 0) await Task.Delay((int)delay, token);
            nextSearch = Environment.TickCount64 + 1100;
            data = await fetch(url, token);
        }
        finally { searches.Release(); }

        using var document = JsonDocument.Parse(data);
        var matches = new List<Match>();
        foreach (var group in document.RootElement.GetProperty("release-groups").EnumerateArray())
        {
            var id = group.GetProperty("id").GetGuid();
            var names = group.GetProperty("artist-credit").EnumerateArray().Select(a => a.GetProperty("name").GetString());
            matches.Add(new Match($"{string.Join(", ", names)} — {group.GetProperty("title").GetString()} (Cover Art Archive)",
                $"https://coverartarchive.org/release-group/{id}/front-1200"));
        }
        return matches.ToArray();
    }

    static async Task<Match[]> AppleAsync(string title, string artist, Func<string, CancellationToken, Task<byte[]>> fetch, CancellationToken token)
    {
        var term = Uri.EscapeDataString(Words($"{title} {artist}"));
        var data = await fetch($"https://itunes.apple.com/search?media=music&entity=album&limit=10&term={term}", token);
        using var document = JsonDocument.Parse(data);
        var matches = new List<Match>();
        foreach (var item in document.RootElement.GetProperty("results").EnumerateArray())
        {
            if (!item.TryGetProperty("artworkUrl100", out var artwork) ||
                !Uri.TryCreate(artwork.GetString(), UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                !uri.Host.EndsWith(".mzstatic.com", StringComparison.OrdinalIgnoreCase)) continue;
            var album = item.GetProperty("collectionName").GetString()!;
            var name = item.GetProperty("artistName").GetString();
            var tracks = item.TryGetProperty("trackCount", out var count) ? $" · {count} tracks" : "";
            matches.Add(new Match($"{name} — {album}{tracks} (iTunes)", uri.AbsoluteUri.Replace("100x100bb.", "800x800bb.")));
        }
        return matches.DistinctBy(m => m.Url).ToArray();
    }
}
