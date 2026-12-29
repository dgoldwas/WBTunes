using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using WBTunes.Core;

namespace WBTunes.Audio;

public sealed record ShareTicket(string Address, int Port, string Secret, string Fingerprint, string LibraryId, string LibraryName = "", string HostName = "");
public static class HomeShareStorage
{
    public static T? Read<T>(LibraryStore store, string key)
    {
        var value = store.GetSetting(key);
        return string.IsNullOrEmpty(value) ? default : JsonSerializer.Deserialize<T>(ProtectedData.Unprotect(Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser));
    }
    public static void Write<T>(LibraryStore store, string key, T value) => store.SetSetting(key, Convert.ToBase64String(ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(value), null, DataProtectionScope.CurrentUser)));
}
internal sealed record ShareIdentity(string Secret, string Certificate, int Port);
public static class HomeShareCode
{
    public static ShareTicket Parse(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) throw new InvalidDataException("Paste the connection code into the connection-code box, then click Connect.");
        if (code.Length > 8192) throw new InvalidDataException("The connection code is too long. Copy the complete code from the sharing computer.");
        try
        {
            var ticket = JsonSerializer.Deserialize<ShareTicket>(Convert.FromBase64String(code.Trim()));
            if (ticket == null || string.IsNullOrWhiteSpace(ticket.Address) || ticket.Port is < 1 or > 65535 ||
                string.IsNullOrWhiteSpace(ticket.LibraryId) || !IsHex(ticket.Secret, 64) || !IsHex(ticket.Fingerprint, 64))
                throw new InvalidDataException("The connection code is incomplete. Copy the entire code from the sharing computer.");
            return ticket;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        { throw new InvalidDataException("This is not a valid WBTunes connection code. Copy the entire code from the sharing computer and paste it into the connection-code box.", ex); }
    }
    private static bool IsHex(string? text, int length) => text?.Length == length && text.All(Uri.IsHexDigit);
}
public sealed record SharedTrack(long Id, string Extension, Track Metadata);
internal sealed record ShareRequest(string Secret, string Operation, long TrackId = 0, int Offset = 0, string Search = "", TrackQuery? Query = null, string Field = "");
internal sealed record ShareResponse(bool Success, string Error = "", long Length = 0, List<SharedTrack>? Tracks = null, LibrarySummary? Summary = null, List<string>? Values = null, Dictionary<string, long>? Groups = null);

/// <summary>Explicitly paired, certificate-pinned LAN sharing. No local paths are exposed to peers.</summary>
public sealed class HomeShareServer : IDisposable
{
    private readonly LibraryStore store;
    private readonly TcpListener listener;
    private readonly X509Certificate2 certificate;
    private readonly CancellationTokenSource stopped = new();
    private readonly string secret;
    private readonly string libraryId;
    private readonly string libraryName;
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public HomeShareServer(LibraryStore library, string name = "", bool persistent = false)
    {
        store = library; libraryName = name;
        libraryId = library.GetSetting("home-share-id") ?? Guid.NewGuid().ToString("N");
        library.SetSetting("home-share-id", libraryId);
        var identity = persistent ? HomeShareStorage.Read<ShareIdentity>(store, "home-share-identity-v1") : null;
        if (identity == null)
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=WBTunes Home Sharing", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var temporaryCertificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(20));
            identity = new ShareIdentity(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), Convert.ToBase64String(temporaryCertificate.Export(X509ContentType.Pfx)), 0);
        }
        secret = identity.Secret;
        certificate = new X509Certificate2(Convert.FromBase64String(identity.Certificate), (string?)null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
        listener = new TcpListener(Dlna.LocalNetwork.ListenOn, identity.Port); listener.Start();
        if (persistent && identity.Port == 0) HomeShareStorage.Write(store, "home-share-identity-v1", identity with { Port = Port });
        _ = AcceptAsync();
    }
    public ShareTicket Ticket(string address) => new(address, Port, secret, Convert.ToHexString(SHA256.HashData(certificate.RawData)), libraryId, libraryName,
        IPAddress.TryParse(address, out var ip) && IPAddress.IsLoopback(ip) ? "" : Dns.GetHostName());
    private async Task AcceptAsync()
    {
        while (!stopped.IsCancellationRequested)
        {
            try { var client = await listener.AcceptTcpClientAsync(stopped.Token); _ = HandleAsync(client); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (stopped.IsCancellationRequested) { break; }
        }
    }
    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        using (var tls = new SslStream(client.GetStream(), false))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopped.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(20));
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, timeout.Token);
                var request = await ShareWire.ReadAsync<ShareRequest>(tls, timeout.Token);
                if (request == null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(request.Secret ?? ""), Encoding.UTF8.GetBytes(secret)))
                { await ShareWire.WriteAsync(tls, new ShareResponse(false, "Pairing code rejected."), timeout.Token); return; }
                if (request.Operation == "ping") await ShareWire.WriteAsync(tls, new ShareResponse(true), timeout.Token);
                else if (request.Operation == "list")
                {
                    var tracks = store.QueryTracks(new TrackQuery { Offset = Math.Max(0, request.Offset), Limit = 500, Search = request.Search ?? "" });
                    var results = tracks.Select(t => { var ext = Path.GetExtension(t.Location); t.Location = ""; t.SourceLocation = ""; return new SharedTrack(t.Id, ext, t); }).ToList();
                    await ShareWire.WriteAsync(tls, new ShareResponse(true, Tracks: results), timeout.Token);
                }
                else if (request.Operation == "browse")
                {
                    var query = request.Query ?? new TrackQuery();
                    query.Offset = Math.Max(0, query.Offset); query.Limit = Math.Clamp(query.Limit, 1, 500);
                    var summary = store.GetSummary(query);
                    var results = store.QueryTracks(query).Select(t => { var ext = Path.GetExtension(t.Location); t.Location = ""; t.SourceLocation = ""; return new SharedTrack(t.Id, ext, t); }).ToList();
                    await ShareWire.WriteAsync(tls, new ShareResponse(true, Tracks: results, Summary: summary), timeout.Token);
                }
                else if (request.Operation == "facet" || request.Operation == "groups")
                {
                    var query = request.Query ?? new TrackQuery();
                    if (request.Operation == "facet") await ShareWire.WriteAsync(tls, new ShareResponse(true, Values: store.GetFacets(request.Field, query).ToList()), timeout.Token);
                    else await ShareWire.WriteAsync(tls, new ShareResponse(true, Groups: store.GetGroupCounts(request.Field, query).ToDictionary(x => x.Key, x => x.Value)), timeout.Token);
                }
                else if (request.Operation == "get")
                {
                    var track = store.GetTrack(request.TrackId);
                    if (track == null || !File.Exists(track.Location)) { await ShareWire.WriteAsync(tls, new ShareResponse(false, "The audio file is unavailable."), timeout.Token); return; }
                    using var file = new FileStream(track.Location, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
                    await ShareWire.WriteAsync(tls, new ShareResponse(true, Length: file.Length), timeout.Token);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[131072]; int read;
                    while ((read = await file.ReadAsync(buffer, timeout.Token)) > 0) { hash.AppendData(buffer, 0, read); await tls.WriteAsync(buffer.AsMemory(0, read), timeout.Token); }
                    await tls.WriteAsync(hash.GetHashAndReset(), timeout.Token); await tls.FlushAsync(timeout.Token);
                }
                else await ShareWire.WriteAsync(tls, new ShareResponse(false, "Unknown request."), timeout.Token);
            }
            catch (Exception ex) when (ex is IOException or AuthenticationException or OperationCanceledException or JsonException or SocketException) { System.Diagnostics.Debug.WriteLine(ex); }
        }
    }
    public void Dispose() { stopped.Cancel(); listener.Stop(); certificate.Dispose(); stopped.Dispose(); }
}

public sealed class HomeShareClient
{
    private readonly ShareTicket ticket;
    public HomeShareClient(ShareTicket ticket) { this.ticket = ticket; }
    private async Task<(TcpClient Client, SslStream Tls)> ConnectAsync(CancellationToken cancellationToken)
    {
        var client = new TcpClient();
        try
        {
            // A machine name can follow DHCP address changes; retain the original address as a fallback.
            if (!string.IsNullOrWhiteSpace(ticket.HostName) && ticket.HostName != ticket.Address)
            {
                try { await client.ConnectAsync(ticket.HostName, ticket.Port, cancellationToken); }
                catch (SocketException) { client.Dispose(); client = new TcpClient(); await client.ConnectAsync(ticket.Address, ticket.Port, cancellationToken); }
            }
            else await client.ConnectAsync(ticket.Address, ticket.Port, cancellationToken);
            var tls = new SslStream(client.GetStream(), false, (_, cert, _, _) => cert != null &&
                CryptographicOperations.FixedTimeEquals(SHA256.HashData(cert.GetRawCertData()), Convert.FromHexString(ticket.Fingerprint)));
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "WBTunes Home Sharing", EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, cancellationToken);
            return (client, tls);
        }
        catch { client.Dispose(); throw; }
    }
    public async Task PingAsync(CancellationToken token = default)
    {
        var (client, tls) = await ConnectAsync(token); using (client) using (tls)
        {
            await ShareWire.WriteAsync(tls, new ShareRequest(ticket.Secret, "ping"), token);
            var response = await ShareWire.ReadAsync<ShareResponse>(tls, token);
            if (response?.Success != true) throw new IOException(response?.Error ?? "Invalid sharing response.");
        }
    }
    public async Task<IReadOnlyList<SharedTrack>> ListPageAsync(int offset, string search = "", CancellationToken cancellationToken = default)
    {
        var (client, tls) = await ConnectAsync(cancellationToken); using (client) using (tls)
        {
            await ShareWire.WriteAsync(tls, new ShareRequest(ticket.Secret, "list", Offset: Math.Max(0, offset), Search: search), cancellationToken);
            var response = await ShareWire.ReadAsync<ShareResponse>(tls, cancellationToken) ?? throw new IOException("Invalid library response.");
            if (!response.Success) throw new IOException(response.Error);
            return response.Tracks ?? throw new IOException("Invalid library response.");
        }
    }
    public async Task<(IReadOnlyList<SharedTrack> Tracks, LibrarySummary Summary)> BrowseAsync(TrackQuery query, CancellationToken cancellationToken = default)
    {
        var (client, tls) = await ConnectAsync(cancellationToken); using (client) using (tls)
        {
            await ShareWire.WriteAsync(tls, new ShareRequest(ticket.Secret, "browse", Query: query), cancellationToken);
            var response = await ShareWire.ReadAsync<ShareResponse>(tls, cancellationToken) ?? throw new IOException("Invalid library response.");
            if (!response.Success) throw new IOException(response.Error);
            return (response.Tracks ?? throw new IOException("Missing shared tracks."), response.Summary ?? throw new IOException("Missing shared library summary."));
        }
    }
    private async Task<ShareResponse> ReadViewAsync(string operation, string field, TrackQuery query, CancellationToken token)
    {
        var (client, tls) = await ConnectAsync(token); using (client) using (tls)
        {
            await ShareWire.WriteAsync(tls, new ShareRequest(ticket.Secret, operation, Query: query, Field: field), token);
            var response = await ShareWire.ReadAsync<ShareResponse>(tls, token) ?? throw new IOException("Invalid shared view response.");
            if (!response.Success) throw new IOException(response.Error);
            return response;
        }
    }
    public async Task<IReadOnlyList<string>> GetFacetsAsync(string field, TrackQuery query, CancellationToken token = default) => (await ReadViewAsync("facet", field, query, token)).Values ?? throw new IOException("Missing shared filter values.");
    public async Task<IReadOnlyDictionary<string, long>> GetGroupsAsync(string field, TrackQuery query, CancellationToken token = default) => (await ReadViewAsync("groups", field, query, token)).Groups ?? throw new IOException("Missing shared group values.");
    public async Task<IReadOnlyList<SharedTrack>> ListAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<SharedTrack>();
        for (int offset = 0; ; offset += 500)
        {
            var page = await ListPageAsync(offset, cancellationToken: cancellationToken); result.AddRange(page);
            if (page.Count < 500) break;
        }
        return result;
    }
    public async Task DownloadAsync(SharedTrack track, string destination, CancellationToken cancellationToken = default, IProgress<(long Bytes, long Total)>? progress = null)
    {
        var (client, tls) = await ConnectAsync(cancellationToken); using (client) using (tls)
        {
            await ShareWire.WriteAsync(tls, new ShareRequest(ticket.Secret, "get", track.Id), cancellationToken);
            var response = await ShareWire.ReadAsync<ShareResponse>(tls, cancellationToken) ?? throw new IOException("Invalid transfer response.");
            if (!response.Success) throw new IOException(response.Error);
            if (response.Length < 0 || response.Length > 100L * 1024 * 1024 * 1024) throw new IOException("Invalid audio file size.");
            var created = false;
            try
            {
                using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
                created = true;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[131072]; long remaining = response.Length; var lastReport = Environment.TickCount64;
                while (remaining > 0)
                {
                    var count = await tls.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), cancellationToken);
                    if (count == 0) throw new EndOfStreamException();
                    hash.AppendData(buffer, 0, count); await file.WriteAsync(buffer.AsMemory(0, count), cancellationToken); remaining -= count;
                    if (progress != null && (remaining == 0 || Environment.TickCount64 - lastReport >= 250)) { progress.Report((response.Length - remaining, response.Length)); lastReport = Environment.TickCount64; }
                }
                var digest = new byte[32]; await tls.ReadExactlyAsync(digest, cancellationToken);
                if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), digest)) throw new IOException("The transferred file failed verification.");
            }
            catch { if (created && File.Exists(destination)) File.Delete(destination); throw; }
        }
    }
}

internal static class ShareWire
{
    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value); if (bytes.Length > 4 * 1024 * 1024) throw new IOException("Share response too large.");
        var size = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(bytes.Length));
        await stream.WriteAsync(size, token); await stream.WriteAsync(bytes, token); await stream.FlushAsync(token);
    }
    public static async Task<T?> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        var header = new byte[4]; await stream.ReadExactlyAsync(header, token);
        var length = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(header));
        if (length < 0 || length > 4 * 1024 * 1024) throw new IOException("Invalid share message size.");
        var bytes = new byte[length]; await stream.ReadExactlyAsync(bytes, token); return JsonSerializer.Deserialize<T>(bytes);
    }
}
