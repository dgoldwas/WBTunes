using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WBTunes.Audio;

/// <summary>A shared zip as Active Shares lists it.</summary>
public sealed record SharedFile(string Token, string Name, string Path, string Link, DateTime Created, long Size, bool HasPassword, int Downloads, DateTime? LastDownloaded);

/// <summary>Serves the shared zips in one folder on 127.0.0.1, each at a link nobody can guess; Tailscale Funnel carries it to the internet.
/// Only files given a link are served, so a link stops working when its share is removed, its zip is deleted or WBTunes closes.
/// A share with a password shows a sign-in page first, then remembers the visitor with a cookie so downloads can resume.</summary>
public sealed class ShareServer : IDisposable
{
    public const int Port = 47824;
    /// <summary>Where Funnel mounts WBTunes on the computer's https://….ts.net address, beside anything else served there.</summary>
    public const string MountPath = "/wbtunes";
    const int TriesBeforeLockout = 5;
    static readonly TimeSpan Lockout = TimeSpan.FromMinutes(1);

    sealed class Record
    {
        public string Token { get; set; } = ""; public string FileName { get; set; } = ""; public string Link { get; set; } = "";
        public DateTime Created { get; set; }
        /// <summary>Kept encrypted for this Windows user, so Active Shares can copy it again.</summary>
        public string? Password { get; set; }
        public int Downloads { get; set; } public DateTime? LastDownloaded { get; set; }
    }
    sealed class Registry { public string Secret { get; set; } = ""; public List<Record> Shares { get; set; } = new(); }

    readonly string registryPath;
    readonly object gate = new();
    readonly Registry registry;
    readonly Dictionary<string, (int Failures, DateTime Until)> attempts = new(StringComparer.Ordinal);
    readonly CancellationTokenSource stopping = new();
    TcpListener? listener;
    /// <summary>Raised, on a background thread, when a share is added, changed, removed or downloaded.</summary>
    public event Action? Changed;

    public ShareServer(string folder)
    {
        Folder = folder; registryPath = System.IO.Path.Combine(folder, "shares.json");
        try { registry = JsonSerializer.Deserialize<Registry>(File.ReadAllText(registryPath)) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { registry = new(); }
        if (registry.Secret.Length == 0) registry.Secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    }
    /// <summary>Where shared zips are kept; a zip is shared only while it is here.</summary>
    public string Folder { get; }
    public bool Running => listener != null;

    public void Start()
    {
        if (listener != null) return;
        var started = new TcpListener(IPAddress.Loopback, Port);
        try { started.Start(); }
        catch (SocketException) { throw new InvalidOperationException($"Port {Port} is in use, so WBTunes can't offer shared files. Close the program using it, or another copy of WBTunes, and try again."); }
        listener = started;
        _ = AcceptAsync(started, stopping.Token);
    }

    /// <summary>Gives a zip in <see cref="Folder"/> a link at <paramref name="host"/> and returns the link.</summary>
    public string Add(string zipPath, string host)
    {
        var name = System.IO.Path.GetFileName(zipPath);
        if (!string.Equals(System.IO.Path.GetFullPath(System.IO.Path.Combine(Folder, name)), System.IO.Path.GetFullPath(zipPath), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"{zipPath} is not in the shared files folder {Folder}.");
        var token = Base64Url(RandomNumberGenerator.GetBytes(16));
        var link = $"https://{host}{LinkPath(token, name)}";
        lock (gate) { registry.Shares.Add(new Record { Token = token, FileName = name, Link = link, Created = DateTime.UtcNow }); Save(); }
        Changed?.Invoke();
        return link;
    }
    public static string LinkPath(string token, string fileName) => $"{MountPath}/s/{token}/{Uri.EscapeDataString(fileName)}";

    /// <summary>The shares whose zips are still here, newest first. Shares whose zips were deleted are forgotten.</summary>
    public IReadOnlyList<SharedFile> Shares()
    {
        lock (gate)
        {
            if (registry.Shares.RemoveAll(share => !File.Exists(FilePath(share))) > 0) Save();
            return registry.Shares.OrderByDescending(share => share.Created).Select(share =>
            {
                var path = FilePath(share);
                long size; try { size = new FileInfo(path).Length; } catch (IOException) { size = 0; }
                return new SharedFile(share.Token, share.FileName, path, share.Link, share.Created, size, share.Password != null, share.Downloads, share.LastDownloaded);
            }).ToArray();
        }
    }
    /// <summary>A null or empty password opens the share to anyone with the link. A new password signs out everyone who used the old one.</summary>
    public void SetPassword(string token, string? password)
    {
        lock (gate)
        {
            var share = registry.Shares.FirstOrDefault(s => s.Token == token) ?? throw new InvalidOperationException("That share no longer exists.");
            share.Password = string.IsNullOrEmpty(password) ? null : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(password), null, DataProtectionScope.CurrentUser));
            attempts.Remove(token); Save();
        }
        Changed?.Invoke();
    }
    public string? Password(string token) { lock (gate) return registry.Shares.FirstOrDefault(s => s.Token == token) is { } share ? Reveal(share) : null; }
    /// <summary>Ends a share's link. The zip itself is left for the caller to delete.</summary>
    public void Remove(string token)
    {
        lock (gate) { registry.Shares.RemoveAll(s => s.Token == token); attempts.Remove(token); Save(); }
        Changed?.Invoke();
    }

    string FilePath(Record share) => System.IO.Path.Combine(Folder, System.IO.Path.GetFileName(share.FileName));
    static string? Reveal(Record share)
    {
        if (share.Password == null) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(share.Password), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }
    void Save()
    {
        var temporary = registryPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(registry));
        File.Move(temporary, registryPath, overwrite: true);
    }

    /// <summary>The share a request path asks for, or null. Funnel may pass the path with or without <see cref="MountPath"/> in front.</summary>
    Record? Find(string requestPath)
    {
        var path = requestPath.Split('?', 2)[0];
        if (path.StartsWith(MountPath + "/", StringComparison.Ordinal)) path = path[MountPath.Length..];
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] != "s") return null;
        lock (gate) return registry.Shares.FirstOrDefault(s => s.Token == parts[1]) is { } share && File.Exists(FilePath(share)) ? share : null;
    }
    /// <summary>The cookie a visitor gets for the right password; it changes when the password does.</summary>
    string Pass(Record share, string password)
    {
        using var hmac = new HMACSHA256(Convert.FromBase64String(registry.Secret));
        return Base64Url(hmac.ComputeHash(Encoding.UTF8.GetBytes(share.Token + "\n" + password)));
    }
    static string CookieName(Record share) => "wbtunes_" + share.Token;

    async Task AcceptAsync(TcpListener server, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await server.AcceptTcpClientAsync(cancellationToken); }
            catch (Exception) when (cancellationToken.IsCancellationRequested) { return; }
            catch (SocketException) { continue; }
            _ = Task.Run(async () => { using (client) { try { await ServeAsync(client.GetStream(), cancellationToken); } catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { } } });
        }
    }

    /// <summary>Answers one request: a GET or HEAD for the zip (including a single byte range, so an interrupted download can resume), or a password sent from the sign-in page.</summary>
    async Task ServeAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var head = await ReadHeadAsync(stream, timeout.Token);
        if (head == null) return;
        var lines = head.Split("\r\n");
        var request = lines[0].Split(' ');
        if (request.Length < 3) { await RespondAsync(stream, 400, "Bad Request", cancellationToken); return; }
        var method = request[0]; var target = request[1].Split('?', 2)[0];
        string? Header(string name) => lines.Skip(1).Select(line => line.Split(':', 2)).FirstOrDefault(pair => pair.Length == 2 && pair[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))?[1].Trim();
        if (method != "GET" && method != "HEAD" && method != "POST") { await RespondAsync(stream, 405, "Method Not Allowed", cancellationToken, "Allow: GET, HEAD, POST\r\n"); return; }
        if (Find(target) is not { } share) { await RespondAsync(stream, 404, "Not Found", cancellationToken); return; }
        string? password; lock (gate) password = Reveal(share);

        if (method == "POST")
        {
            if (password == null) { await RedirectAsync(stream, target, null, cancellationToken); return; }
            var length = int.TryParse(Header("Content-Length"), out var n) ? n : -1;
            if (length is < 0 or > 4096) { await RespondAsync(stream, 400, "Bad Request", cancellationToken); return; }
            var body = new byte[length];
            await stream.ReadExactlyAsync(body, timeout.Token);
            var tried = Form(Encoding.UTF8.GetString(body)).GetValueOrDefault("password") ?? "";
            DateTime until; lock (gate) until = attempts.GetValueOrDefault(share.Token).Until;
            if (DateTime.UtcNow < until) { await SignInAsync(stream, share, "Too many wrong passwords. Wait a minute and try again.", cancellationToken); return; }
            if (CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(tried), Encoding.UTF8.GetBytes(password)))
            {
                lock (gate) attempts.Remove(share.Token);
                await RedirectAsync(stream, target, $"{CookieName(share)}={Pass(share, password)}; Path=/; Max-Age=2592000; Secure; HttpOnly; SameSite=Lax", cancellationToken);
                return;
            }
            lock (gate)
            {
                var failures = attempts.GetValueOrDefault(share.Token).Failures + 1;
                attempts[share.Token] = failures >= TriesBeforeLockout ? (0, DateTime.UtcNow + Lockout) : (failures, DateTime.MinValue);
            }
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            await SignInAsync(stream, share, "That password isn't right.", cancellationToken);
            return;
        }
        if (password != null)
        {
            var cookies = (Header("Cookie") ?? "").Split(';').Select(c => c.Trim().Split('=', 2)).Where(c => c.Length == 2).ToLookup(c => c[0], c => c[1]);
            var expected = Pass(share, password);
            if (!cookies[CookieName(share)].Any(value => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(value), Encoding.ASCII.GetBytes(expected))))
            {
                if (method == "HEAD") await RespondAsync(stream, 401, "Unauthorized", cancellationToken);
                else await SignInAsync(stream, share, null, cancellationToken);
                return;
            }
        }

        var file = FilePath(share);
        using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, useAsync: true);
        var fileLength = source.Length; long start = 0, end = fileLength - 1; var partial = false;
        if (Header("Range") is { } range && ParseRange(range, fileLength) is var (from, to))
        {
            if (from < 0) { await RespondAsync(stream, 416, "Range Not Satisfiable", cancellationToken, $"Content-Range: bytes */{fileLength}\r\n"); return; }
            start = from; end = to; partial = true;
        }
        var count = fileLength == 0 ? 0 : end - start + 1;
        var name = System.IO.Path.GetFileName(file);
        var ascii = new string(name.Select(c => c is >= ' ' and < (char)127 and not '"' and not '\\' ? c : '_').ToArray());
        var headers = new StringBuilder()
            .Append(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n")
            .Append("Content-Type: application/zip\r\n")
            .Append($"Content-Disposition: attachment; filename=\"{ascii}\"; filename*=UTF-8''{Uri.EscapeDataString(name)}\r\n")
            .Append($"Content-Length: {count}\r\nAccept-Ranges: bytes\r\n")
            .Append(partial ? $"Content-Range: bytes {start}-{end}/{fileLength}\r\n" : "")
            .Append($"Last-Modified: {File.GetLastWriteTimeUtc(file):R}\r\nCache-Control: private, no-store\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers.ToString()), cancellationToken);
        if (method == "HEAD" || count == 0) return;
        // A download is counted when it starts from the beginning, so resuming one doesn't count twice.
        if (start == 0) { lock (gate) { share.Downloads++; share.LastDownloaded = DateTime.UtcNow; Save(); } Changed?.Invoke(); }
        source.Position = start;
        var buffer = new byte[1 << 20];
        for (var left = count; left > 0;)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellationToken);
            if (read == 0) break;
            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken); left -= read;
        }
    }

    /// <summary>"bytes=a-b", "bytes=a-" or "bytes=-n" as an inclusive range; (-1, -1) when it can't be met; null to send the whole file (several ranges, or one this doesn't understand).</summary>
    public static (long From, long To)? ParseRange(string header, long length)
    {
        if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || header.Contains(',')) return null;
        var parts = header[6..].Split('-', 2);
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

    static async Task<string?> ReadHeadAsync(NetworkStream stream, CancellationToken cancellationToken)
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
    static Dictionary<string, string> Form(string body) => body.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(pair => pair.Split('=', 2))
        .GroupBy(pair => Uri.UnescapeDataString(pair[0].Replace('+', ' '))).ToDictionary(g => g.Key, g => Uri.UnescapeDataString((g.First().ElementAtOrDefault(1) ?? "").Replace('+', ' ')));
    static async Task RedirectAsync(NetworkStream stream, string target, string? cookie, CancellationToken cancellationToken)
    {
        var headers = $"HTTP/1.1 303 See Other\r\nLocation: {target}\r\n{(cookie == null ? "" : "Set-Cookie: " + cookie + "\r\n")}Cache-Control: no-store\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), cancellationToken);
    }
    /// <summary>The page a password-protected link opens to; it sends the password back to the same address.</summary>
    static async Task SignInAsync(NetworkStream stream, Record share, string? problem, CancellationToken cancellationToken)
    {
        var name = WebUtility.HtmlEncode(share.FileName);
        var message = problem == null ? "<p>This download needs a password.</p>" : $"<p class=\"problem\">{WebUtility.HtmlEncode(problem)}</p>";
        var html = "<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><meta name=\"robots\" content=\"noindex\">" +
            $"<title>{name}</title><style>" +
            "body{font:16px/1.5 \"Segoe UI\",system-ui,sans-serif;margin:0;min-height:100vh;display:grid;place-items:center;background:#f4f1ea;color:#222}" +
            "form{background:#fff;padding:28px;border-radius:14px;box-shadow:0 8px 30px #0002;width:min(360px,calc(100vw - 32px));box-sizing:border-box}" +
            "h1{font-size:18px;margin:0 0 4px;word-break:break-word}p{margin:0 0 16px;color:#666}.problem{color:#b3261e}" +
            "input,button{font:inherit;width:100%;box-sizing:border-box;padding:10px 12px;border-radius:8px;border:1px solid #ccc}button{margin-top:12px;background:#222;color:#fff;border:0;cursor:pointer}" +
            "@media(prefers-color-scheme:dark){body{background:#1b1b1d;color:#eee}form{background:#2a2a2d}p{color:#aaa}.problem{color:#f2b8b5}input{background:#1b1b1d;color:#eee;border-color:#555}button{background:#f0d98a;color:#222}}" +
            $"</style><form method=\"post\"><h1>{name}</h1>{message}" +
            "<input type=\"password\" name=\"password\" placeholder=\"Password\" autofocus required autocomplete=\"current-password\"><button type=\"submit\">Download</button></form></html>";
        var body = Encoding.UTF8.GetBytes(html);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 401 Unauthorized\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"), cancellationToken);
        await stream.WriteAsync(body, cancellationToken);
    }
    static async Task RespondAsync(NetworkStream stream, int status, string reason, CancellationToken cancellationToken, string extraHeaders = "")
    {
        var body = Encoding.UTF8.GetBytes(status == 404 ? "This shared file isn't available. It may have been removed, or the computer sharing it may be off.\n" : reason + "\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {reason}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\n{extraHeaders}Connection: close\r\n\r\n"), cancellationToken);
        await stream.WriteAsync(body, cancellationToken);
    }
    static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public void Dispose() { stopping.Cancel(); listener?.Stop(); listener = null; }
}
