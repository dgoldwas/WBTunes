using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace WBTunes.Desktop;

internal static class CoverSearch
{
    static readonly HttpClient client = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 8 * 1024 * 1024 };
    static readonly SemaphoreSlim searches = new(1);
    static long nextSearch;

    static CoverSearch()
    {
        var version = typeof(CoverSearch).Assembly.GetName().Version;
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"WBTunes/{version} (https://github.com/dgoldwas/WBTunes)");
    }

    static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    public static async Task<(byte[] Image, string Caption)> FindAsync(string album, string artist, CancellationToken token)
    {
        var query = "releasegroup:" + Quote(album);
        if (artist.Length > 0) query += " AND artist:" + Quote(artist);
        var url = "https://musicbrainz.org/ws/2/release-group/?fmt=json&limit=5&query=" + Uri.EscapeDataString(query);
        byte[] data;
        await searches.WaitAsync(token);
        try
        {
            var delay = nextSearch - Environment.TickCount64;
            if (delay > 0) await Task.Delay((int)delay, token);
            nextSearch = Environment.TickCount64 + 1100;
            using var response = await client.GetAsync(url, token);
            data = await response.EnsureSuccessStatusCode().Content.ReadAsByteArrayAsync(token);
        }
        finally { searches.Release(); }

        using var document = JsonDocument.Parse(data);
        foreach (var group in document.RootElement.GetProperty("release-groups").EnumerateArray())
        {
            var id = group.GetProperty("id").GetGuid();
            using var response = await client.GetAsync($"https://coverartarchive.org/release-group/{id}/front-1200", token);
            if (response.StatusCode == HttpStatusCode.NotFound) continue;
            var image = await response.EnsureSuccessStatusCode().Content.ReadAsByteArrayAsync(token);
            var names = group.GetProperty("artist-credit").EnumerateArray().Select(a => a.GetProperty("name").GetString());
            return (image, $"{string.Join(", ", names)} — {group.GetProperty("title").GetString()} (Cover Art Archive)");
        }
        throw new InvalidDataException("No cover found. Try a local image.");
    }
}
