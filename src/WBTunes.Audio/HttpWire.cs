using System.Text;

namespace WBTunes.Audio;

/// <summary>A request line and headers as read by <see cref="HttpWire.ReadHeadAsync"/>.</summary>
public sealed class HttpRequestHead
{
    HttpRequestHead(string method, string target, string query, IReadOnlyList<KeyValuePair<string, string>> headers) { Method = method; Target = target; Query = query; Headers = headers; }
    public string Method { get; }
    /// <summary>The path asked for, without its query string.</summary>
    public string Target { get; }
    public string Query { get; }
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; }
    /// <summary>The first header of that name, ignoring case, or null.</summary>
    public string? Header(string name) => Headers.FirstOrDefault(pair => pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } found ? found.Value : null;

    /// <summary>The head of a request, or null when its request line isn't "METHOD target HTTP/x".</summary>
    public static HttpRequestHead? Parse(string head)
    {
        var lines = head.Split("\r\n");
        var request = lines[0].Split(' ');
        if (request.Length < 3 || request[0].Length == 0 || request[1].Length == 0) return null;
        var target = request[1].Split('?', 2);
        var headers = lines.Skip(1).Select(line => line.Split(':', 2)).Where(pair => pair.Length == 2)
            .Select(pair => new KeyValuePair<string, string>(pair[0].Trim(), pair[1].Trim())).ToArray();
        return new HttpRequestHead(request[0], target[0], target.Length > 1 ? target[1] : "", headers);
    }
}

/// <summary>The plain HTTP/1.1 pieces WBTunes' small servers share: reading a request head, reading a byte range and sending part of a file.</summary>
public static class HttpWire
{
    /// <summary>Reads up to the blank line that ends a request head, one byte at a time so nothing after it is consumed. Null when the
    /// connection closes first or the head is over 16 KB.</summary>
    public static async Task<string?> ReadHeadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new List<byte>(1024); var buffer = new byte[1];
        while (bytes.Count < 16384)
        {
            if (await stream.ReadAsync(buffer, cancellationToken) == 0) return null;
            bytes.Add(buffer[0]);
            if (bytes.Count >= 4 && bytes[^4] == '\r' && bytes[^3] == '\n' && bytes[^2] == '\r' && bytes[^1] == '\n') return Encoding.Latin1.GetString(bytes.ToArray(), 0, bytes.Count - 4);
        }
        return null;
    }

    /// <summary>"bytes=a-b", "bytes=a-" or "bytes=-n" as an inclusive range; (-1, -1) when it can't be met; null to send the whole file (several ranges, or one this doesn't understand).</summary>
    public static (long From, long To)? ParseRange(string header, long length)
    {
        if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || header.Contains(',')) return null;
        var parts = header[6..].Trim().Split('-', 2);
        if (parts.Length != 2) return null;
        if (parts[0].Length == 0)
        {
            if (!long.TryParse(parts[1], out var suffix) || suffix <= 0) return null;
            return length == 0 ? (-1, -1) : (Math.Max(0, length - suffix), length - 1);
        }
        if (!long.TryParse(parts[0], out var from) || from < 0) return null;
        var to = length - 1;
        if (parts[1].Length > 0 && (!long.TryParse(parts[1], out to) || to < from)) return null;
        return from >= length ? (-1, -1) : (from, Math.Min(to, length - 1));
    }

    /// <summary>Copies <paramref name="count"/> bytes of <paramref name="source"/> from <paramref name="start"/>, stopping early if the file ends.</summary>
    public static async Task CopyRangeAsync(Stream source, Stream destination, long start, long count, CancellationToken cancellationToken)
    {
        source.Position = start;
        var buffer = new byte[(int)Math.Clamp(count, 1, 1 << 20)];
        for (var left = count; left > 0;)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellationToken);
            if (read == 0) break;
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken); left -= read;
        }
    }
}
