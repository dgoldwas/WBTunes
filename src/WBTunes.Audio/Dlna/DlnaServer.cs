using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using WBTunes.Core;

namespace WBTunes.Audio.Dlna;

/// <summary>What the DLNA server needs from the app. The friendly name, device id and icons are fixed for a server's lifetime.</summary>
public sealed class DlnaServerOptions
{
    public required string FriendlyName { get; init; }
    /// <summary>Kept in settings so clients recognise the server after a restart.</summary>
    public required Guid DeviceId { get; init; }
    public required string Version { get; init; }
    public DlnaCatalogOptions Catalog { get; init; } = new(false, true);
    /// <summary>The HTTP port; when it's taken, any free port is used instead. 0 always picks a free port.</summary>
    public int Port { get; init; } = DlnaServer.DefaultPort;
    /// <summary>Off for tests: no SSDP socket on UDP 1900.</summary>
    public bool Discovery { get; init; } = true;
    public IReadOnlyList<DlnaIcon> Icons { get; init; } = Array.Empty<DlnaIcon>();
    public required string ArtworkFolder { get; init; }
    public long ArtworkCacheBytes { get; init; } = 200L * 1024 * 1024;
    /// <summary>Fits a cover within size × size pixels and encodes it as JPEG.</summary>
    public required Func<byte[], int, byte[]?> ResizeArtwork { get; init; }
    /// <summary>Receives a line for each request and for problems, from any thread.</summary>
    public Action<string>? Log { get; init; }
}

/// <summary>A device that has used the server.</summary>
public sealed record DlnaClient(IPAddress Address, string UserAgent, DateTime FirstSeen, DateTime LastSeen);

/// <summary>The server as Preferences shows it. <see cref="Problem"/> explains a port or socket failure.</summary>
public sealed record DlnaStatus(bool Running, int Port, IReadOnlyList<string> Addresses, string? Problem, IReadOnlyList<DlnaClient> Clients);

/// <summary>
/// A DLNA/UPnP media server for the library, audio only, running inside the desktop app (docs/adr/0001). HTTP on <see cref="DefaultPort"/>
/// serves the descriptions, the SOAP actions, event subscriptions, the audio files and their covers; SSDP makes it discoverable.
/// Only clients on this computer's local subnets are answered, since DLNA has no sign-in, and URLs name track ids, never file paths.
/// </summary>
public sealed class DlnaServer : IDisposable
{
    public const int DefaultPort = 47825;
    static readonly Regex MediaPath = new(@"^/dlna/media/([1-9][0-9]{0,17})(\.[A-Za-z0-9]{1,6})?$", RegexOptions.CultureInvariant);
    static readonly Regex ArtPath = new(@"^/dlna/art/([1-9][0-9]{0,17})-([0-9]{1,4})\.jpg$", RegexOptions.CultureInvariant);
    static readonly HttpClient EventClient = new() { Timeout = TimeSpan.FromSeconds(5) };

    readonly LibraryStore store;
    readonly DlnaServerOptions options;
    readonly DlnaCatalog catalog;
    readonly DlnaArtwork artwork;
    readonly string server;
    readonly CancellationTokenSource stopping = new();
    readonly ConcurrentDictionary<IPAddress, DlnaClient> clients = new();
    readonly ConcurrentDictionary<string, Subscription> subscriptions = new(StringComparer.OrdinalIgnoreCase);
    readonly object gate = new();
    IReadOnlyList<LocalSubnet> subnets = Array.Empty<LocalSubnet>();
    TcpListener? listener;
    SsdpResponder? ssdp;
    string? httpProblem, ssdpProblem;
    Timer? rebindTimer;
    bool disposed;

    /// <summary>Raised on a background thread when a new device connects or the server's addresses or problems change.</summary>
    public event Action? Changed;

    public DlnaServer(LibraryStore store, DlnaServerOptions options)
    {
        this.store = store; this.options = options;
        catalog = new DlnaCatalog(store, options.Catalog) { RootTitle = options.FriendlyName };
        artwork = new DlnaArtwork(options.ArtworkFolder, options.ArtworkCacheBytes, options.ResizeArtwork);
        server = $"Windows/{Environment.OSVersion.Version.Major}.{Environment.OSVersion.Version.Minor} UPnP/1.0 DLNADOC/1.50 WBTunes/{options.Version}";
    }

    public int Port { get; private set; }
    public bool Running => listener != null;
    public DlnaCatalog Catalog => catalog;

    /// <summary>Follows a change to Use album artists or Group compilations; clients see it at their next browse.</summary>
    public void SetCatalogOptions(DlnaCatalogOptions value) => catalog.Options = value;

    public DlnaStatus Status
    {
        get
        {
            var problem = string.Join(" ", new[] { httpProblem, ssdpProblem }.Where(p => p != null));
            var addresses = Running ? LocalNetwork.ForDiscovery(subnets).Select(s => $"http://{s.Address}:{Port.ToString(CultureInfo.InvariantCulture)}/").ToArray() : Array.Empty<string>();
            return new DlnaStatus(Running, Port, addresses, problem.Length > 0 ? problem : null, clients.Values.OrderByDescending(c => c.LastSeen).ToArray());
        }
    }

    /// <summary>Starts listening. A port or socket failure doesn't throw: it is reported in <see cref="Status"/>.</summary>
    public void Start()
    {
        if (listener != null || disposed) return;
        subnets = LocalNetwork.PrivateSubnets();
        foreach (var port in options.Port == 0 ? new[] { 0 } : new[] { options.Port, 0 })
        {
            var candidate = new TcpListener(LocalNetwork.ListenOn, port);
            try { candidate.Start(); }
            catch (SocketException ex) { Log($"HTTP: port {port} can't be used: {ex.Message}"); continue; }
            listener = candidate; Port = ((IPEndPoint)candidate.LocalEndpoint).Port;
            break;
        }
        if (listener == null) { httpProblem = $"WBTunes couldn't open a network port for the media server, so devices can't connect."; Changed?.Invoke(); return; }
        httpProblem = null;
        Log($"Started on port {Port}; answering {Describe(subnets)}");
        _ = AcceptAsync(listener, stopping.Token);
        // Grouping a large library takes a moment; doing it now means the first device to browse doesn't wait for it.
        _ = Task.Run(() => { try { catalog.Refresh(); } catch (Exception ex) { Log("Reading the library failed: " + ex.Message); } });
        if (options.Discovery && LocalNetwork.ListenOn.Equals(IPAddress.Any))
        {
            StartDiscovery();
            NetworkChange.NetworkAddressChanged += AddressesChanged;
        }
        Changed?.Invoke();
    }

    void StartDiscovery()
    {
        lock (gate)
        {
            ssdp?.Dispose(); ssdp = null;
            if (disposed) return;
            var announced = LocalNetwork.ForDiscovery(subnets);
            var responder = new SsdpResponder(options.DeviceId, announced, DescriptionUrl, server, options.Log);
            try
            {
                responder.Start(); ssdp = responder;
                ssdpProblem = announced.Count == 0 ? "This computer isn't connected to a local network." : null;
                Log($"Discovery on {Describe(announced)}");
            }
            catch (SocketException ex)
            {
                responder.Dispose();
                ssdpProblem = $"Devices may not find WBTunes on their own, because UDP port {Ssdp.Port} can't be used ({ex.Message}). Players can still be pointed at the address above.";
                Log("SSDP: " + ex.Message);
            }
        }
    }

    string DescriptionUrl(IPAddress local) => $"http://{local}:{Port.ToString(CultureInfo.InvariantCulture)}{DlnaDescriptions.DescriptionPath}";

    /// <summary>Addresses change in bursts (a Wi-Fi reconnect, a VPN), so the sockets are opened again once they settle.</summary>
    void AddressesChanged(object? sender, EventArgs e)
    {
        lock (gate)
        {
            if (disposed) return;
            rebindTimer?.Dispose();
            rebindTimer = new Timer(_ =>
            {
                var now = LocalNetwork.PrivateSubnets();
                if (now.Select(s => (s.Address, s.Mask, s.InterfaceIndex)).SequenceEqual(subnets.Select(s => (s.Address, s.Mask, s.InterfaceIndex)))) return;
                subnets = now;
                Log($"Network addresses changed: now {Describe(now)}");
                StartDiscovery();
                Changed?.Invoke();
            }, null, TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Says goodbye to the network and stops.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            NetworkChange.NetworkAddressChanged -= AddressesChanged;
            rebindTimer?.Dispose();
            ssdp?.Dispose(); ssdp = null;
        }
        stopping.Cancel();
        listener?.Stop(); listener = null;
        Log("Stopped");
    }

    void Log(string line) => options.Log?.Invoke(line);
    static string Describe(IEnumerable<LocalSubnet> subnets) => string.Join(", ", subnets.Select(s => $"{s.Address} ({s.InterfaceName}{(s.Virtual ? ", virtual" : "")})"));

    // ---- HTTP ----

    async Task AcceptAsync(TcpListener server, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await server.AcceptTcpClientAsync(cancellationToken); }
            catch (Exception) when (cancellationToken.IsCancellationRequested) { return; }
            catch (SocketException) { continue; }
            catch (ObjectDisposedException) { return; }
            _ = Task.Run(async () =>
            {
                using (client)
                {
                    try { await ServeAsync(client, cancellationToken); }
                    catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
                    catch (Exception ex) { Log("Request failed: " + ex); }
                }
            });
        }
    }

    long requests;

    /// <summary>What the log says about a request when it ends.</summary>
    sealed class RequestTrace { public string Note = ""; }

    async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
    {
        if (client.Client.RemoteEndPoint is not IPEndPoint remote || client.Client.LocalEndPoint is not IPEndPoint local) return;
        var from = LocalNetwork.Normalize(remote.Address);
        if (!LocalNetwork.IsAllowed(from, subnets)) { Log($"Refused {from}: not on a local network"); return; }
        var stream = new CountingStream(client.GetStream());
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        if (await HttpWire.ReadHeadAsync(stream, timeout.Token) is not { } head) return;
        if (HttpRequestHead.Parse(head) is not { } request) { await RespondAsync(stream, 400, "Bad Request", cancellationToken); return; }
        var userAgent = request.Header("User-Agent") ?? request.Header("X-AV-Client-Info") ?? "";
        NoteClient(from, userAgent);
        var number = Interlocked.Increment(ref requests);
        // Windows on this computer reads the description every few seconds while anything on it searches for devices. Those requests are
        // logged only when they fail, so the log stays about the players on the network.
        var quiet = !IPAddress.IsLoopback(from) && subnets.Any(s => s.Address.Equals(from));
        if (!quiet) Log($"#{number} {from} {request.Method} {request.Target}{(request.Header("SOAPACTION") is { } action ? " " + action : "")}{(request.Header("Range") is { } range ? " Range: " + range : "")} [{userAgent}]");
        var trace = new RequestTrace();
        var watch = Stopwatch.StartNew();
        var ending = "";
        try { await RouteAsync(stream, request, from, local, trace, timeout, cancellationToken); }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { ending = " (server stopped)"; }
        catch (OperationCanceledException) { ending = " (timed out waiting for the request)"; }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { ending = $" (connection closed by {from}: {(ex.InnerException ?? ex).Message})"; }
        finally
        {
            if (!quiet || ending.Length > 0 || stream.Status is not { } answered || !answered.StartsWith('2'))
                Log($"#{number} -> {stream.Status ?? "no response"}, {stream.BodyBytes.ToString("N0", CultureInfo.InvariantCulture)} bytes in {watch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture)} ms{(trace.Note.Length > 0 ? "; " + trace.Note : "")}{ending}");
        }
    }

    async Task RouteAsync(CountingStream stream, HttpRequestHead request, IPAddress from, IPEndPoint local, RequestTrace trace, CancellationTokenSource timeout, CancellationToken cancellationToken)
    {
        var baseUrl = $"http://{LocalNetwork.Normalize(local.Address)}:{Port.ToString(CultureInfo.InvariantCulture)}";
        var path = request.Target;
        var get = request.Method is "GET" or "HEAD";
        var headOnly = request.Method == "HEAD";

        if (get && path == DlnaDescriptions.DescriptionPath) { await XmlAsync(stream, DlnaDescriptions.Device(options.FriendlyName, options.DeviceId, options.Version, options.Icons), headOnly, cancellationToken); return; }
        if (get && path == DlnaDescriptions.ContentDirectoryPath) { await XmlAsync(stream, DlnaDescriptions.ContentDirectory, headOnly, cancellationToken); return; }
        if (get && path == DlnaDescriptions.ConnectionManagerPath) { await XmlAsync(stream, DlnaDescriptions.ConnectionManager, headOnly, cancellationToken); return; }
        if (get && path == DlnaDescriptions.RegistrarPath) { await XmlAsync(stream, DlnaDescriptions.Registrar, headOnly, cancellationToken); return; }
        if (path.StartsWith(DlnaDescriptions.ControlPrefix, StringComparison.Ordinal))
        {
            if (request.Method != "POST") { await RespondAsync(stream, 405, "Method Not Allowed", cancellationToken, "Allow: POST\r\n"); return; }
            await ControlAsync(stream, request, path[DlnaDescriptions.ControlPrefix.Length..], baseUrl, trace, timeout.Token);
            return;
        }
        if (path.StartsWith(DlnaDescriptions.EventPrefix, StringComparison.Ordinal) && request.Method is "SUBSCRIBE" or "UNSUBSCRIBE")
        {
            await EventAsync(stream, request, path[DlnaDescriptions.EventPrefix.Length..], from, cancellationToken);
            return;
        }
        if (get && MediaPath.Match(path) is { Success: true } media) { await MediaAsync(stream, request, long.Parse(media.Groups[1].Value, CultureInfo.InvariantCulture), trace, cancellationToken); return; }
        if (get && ArtPath.Match(path) is { Success: true } art) { await ArtAsync(stream, request, long.Parse(art.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(art.Groups[2].Value, CultureInfo.InvariantCulture), cancellationToken); return; }
        if (get && options.Icons.FirstOrDefault(icon => icon.Path == path) is { } found)
        {
            await SendAsync(stream, 200, "OK", $"Content-Type: {found.MimeType}\r\nContent-Length: {found.Data.Length}\r\n", headOnly ? null : found.Data, cancellationToken);
            return;
        }
        await RespondAsync(stream, 404, "Not Found", cancellationToken);
    }

    void NoteClient(IPAddress address, string userAgent)
    {
        var now = DateTime.UtcNow; var isNew = false;
        clients.AddOrUpdate(address, _ => { isNew = true; return new DlnaClient(address, userAgent, now, now); },
            (_, known) =>
            {
                // Players send several user agents (one for browsing, another for playback); the most descriptive one is kept.
                var agent = userAgent.Length > known.UserAgent.Length ? userAgent : known.UserAgent;
                if (agent != known.UserAgent) isNew = true;
                return known with { UserAgent = agent, LastSeen = now };
            });
        if (isNew) Changed?.Invoke();
    }

    async Task ControlAsync(Stream stream, HttpRequestHead request, string service, string baseUrl, RequestTrace trace, CancellationToken cancellationToken)
    {
        if (service is not ("cd" or "cm" or "msrr")) { await RespondAsync(stream, 404, "Not Found", cancellationToken); return; }
        if (!long.TryParse(request.Header("Content-Length"), NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length > 1 << 20)
        {
            await RespondAsync(stream, length > 1 << 20 ? 413 : 411, length > 1 << 20 ? "Payload Too Large" : "Length Required", cancellationToken);
            return;
        }
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellationToken);
        var type = service switch { "cd" => Ssdp.ContentDirectoryType, "cm" => Ssdp.ConnectionManagerType, _ => Ssdp.RegistrarType };
        string reply; var status = 200;
        try
        {
            var (action, arguments) = DlnaControl.Parse(Encoding.UTF8.GetString(body), request.Header("SOAPACTION"));
            string Argument(string name) => arguments.TryGetValue(name, out var value) ? value : "?";
            trace.Note = action == "Browse"
                ? $"Browse {Argument("ObjectID")} {Argument("BrowseFlag")} from {Argument("StartingIndex")} count {Argument("RequestedCount")}" + (Argument("SortCriteria") is { Length: > 0 } sort and not "?" ? $" sort {sort}" : "")
                : action;
            // Reading the library is synchronous; it runs off the connection's thread so slow reads don't hold up other requests.
            var results = await Task.Run(() => service switch
            {
                "cd" => DlnaControl.ContentDirectory(catalog, action, arguments, baseUrl),
                "cm" => DlnaControl.ConnectionManager(action, arguments),
                _ => DlnaControl.Registrar(action, arguments)
            }, cancellationToken);
            reply = DlnaControl.Envelope(type, action, results);
            if (action == "Browse") trace.Note += $" returned {results.FirstOrDefault(r => r.Item1 == "NumberReturned").Item2} of {results.FirstOrDefault(r => r.Item1 == "TotalMatches").Item2}";
        }
        catch (UpnpException ex) { status = 500; reply = DlnaControl.Fault(ex.Code, ex.Message); trace.Note += $" UPnP error {ex.Code}: {ex.Message}"; }
        catch (Exception ex) when (ex is not OperationCanceledException) { status = 500; reply = DlnaControl.Fault(UpnpException.ActionFailed, "Action failed"); trace.Note += " failed"; Log("Action failed: " + ex); }
        var bytes = Encoding.UTF8.GetBytes(reply);
        await SendAsync(stream, status, status == 200 ? "OK" : "Internal Server Error", $"Content-Type: text/xml; charset=\"utf-8\"\r\nContent-Length: {bytes.Length}\r\nEXT:\r\n", bytes, cancellationToken);
    }

    async Task MediaAsync(Stream stream, HttpRequestHead request, long trackId, RequestTrace trace, CancellationToken cancellationToken)
    {
        var track = await Task.Run(() => catalog.Contains(trackId) ? store.GetTrack(trackId) : null, cancellationToken);
        FileStream? source = null;
        try
        {
            if (track != null) source = new FileStream(track.Location, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"Can't open track {trackId}: {ex.Message}"); }
        if (track == null || source == null) { await RespondAsync(stream, 404, "Not Found", cancellationToken); return; }
        await using (source)
        {
            var length = source.Length; long start = 0, end = length - 1; var partial = false;
            var features = $"contentFeatures.dlna.org: {DlnaFormats.ContentFeatures(track.Location)}\r\ntransferMode.dlna.org: Streaming\r\n";
            if (request.Header("Range") is { } range && HttpWire.ParseRange(range, length) is { } wanted)
            {
                var (from, to) = wanted;
                if (from < 0) { await SendAsync(stream, 416, "Range Not Satisfiable", $"Content-Range: bytes */{length}\r\nContent-Length: 0\r\n", null, cancellationToken); return; }
                start = from; end = to; partial = true;
            }
            var count = length == 0 ? 0 : end - start + 1;
            trace.Note = $"bytes {start}-{end} of {length} ({count.ToString("N0", CultureInfo.InvariantCulture)} to send)";
            var headers = $"Content-Type: {DlnaFormats.MimeType(track.Location)}\r\nContent-Length: {count}\r\nAccept-Ranges: bytes\r\n" +
                (partial ? $"Content-Range: bytes {start}-{end}/{length}\r\n" : "") + features +
                $"Last-Modified: {File.GetLastWriteTimeUtc(track.Location).ToString("R", CultureInfo.InvariantCulture)}\r\n";
            await SendAsync(stream, partial ? 206 : 200, partial ? "Partial Content" : "OK", headers, null, cancellationToken);
            if (request.Method == "HEAD" || count == 0) return;
            await HttpWire.CopyRangeAsync(source, stream, start, count, cancellationToken);
        }
    }

    async Task ArtAsync(Stream stream, HttpRequestHead request, long trackId, int size, CancellationToken cancellationToken)
    {
        var track = size is DidlWriter.ThumbnailSize or DidlWriter.LargeSize ? await Task.Run(() => catalog.Contains(trackId) ? store.GetTrack(trackId) : null, cancellationToken) : null;
        var data = track == null ? null : await artwork.GetAsync(trackId, track.Location, size, cancellationToken);
        if (data == null) { await RespondAsync(stream, 404, "Not Found", cancellationToken); return; }
        var profile = size == DidlWriter.ThumbnailSize ? "JPEG_TN" : "JPEG_MED";
        await SendAsync(stream, 200, "OK", $"Content-Type: image/jpeg\r\nContent-Length: {data.Length}\r\ncontentFeatures.dlna.org: DLNA.ORG_PN={profile};DLNA.ORG_OP=00;DLNA.ORG_CI=0;DLNA.ORG_FLAGS=00D00000000000000000000000000000\r\ntransferMode.dlna.org: Interactive\r\nCache-Control: max-age=86400\r\n",
            request.Method == "HEAD" ? null : data, cancellationToken);
    }

    /// <summary>The connection's stream, noting the status line of the response and how much body followed it, for the log.</summary>
    sealed class CountingStream(NetworkStream inner) : Stream
    {
        public string? Status { get; private set; }
        public long BodyBytes { get; private set; }
        void Count(ReadOnlySpan<byte> data)
        {
            if (Status != null) { BodyBytes += data.Length; return; }
            // The status line and headers are always written in one piece, before any body.
            var head = Encoding.ASCII.GetString(data);
            var line = head.Split("\r\n", 2)[0];
            Status = line.StartsWith("HTTP/1.1 ", StringComparison.Ordinal) ? line[9..] : line;
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) { await inner.WriteAsync(buffer, cancellationToken); Count(buffer.Span); }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override void Write(byte[] buffer, int offset, int count) { inner.Write(buffer, offset, count); Count(buffer.AsSpan(offset, count)); }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override void Flush() => inner.Flush();
        public override bool CanRead => true; public override bool CanWrite => true; public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    // ---- Events ----

    sealed class Subscription(string id, string service, Uri callback, DateTime expires)
    {
        public string Id { get; } = id; public string Service { get; } = service; public Uri Callback { get; } = callback;
        public DateTime Expires { get; set; } = expires; public uint Sequence { get; set; }
    }

    /// <summary>The number of event subscriptions that haven't expired.</summary>
    public int SubscriptionCount => subscriptions.Values.Count(s => s.Expires > DateTime.UtcNow);

    async Task EventAsync(Stream stream, HttpRequestHead request, string service, IPAddress from, CancellationToken cancellationToken)
    {
        if (service is not ("cd" or "cm" or "msrr")) { await RespondAsync(stream, 404, "Not Found", cancellationToken); return; }
        foreach (var expired in subscriptions.Values.Where(s => s.Expires <= DateTime.UtcNow).ToList()) subscriptions.TryRemove(expired.Id, out _);
        var sid = request.Header("SID"); var callback = request.Header("CALLBACK"); var nt = request.Header("NT");
        if (request.Method == "UNSUBSCRIBE")
        {
            if (sid == null) { await RespondAsync(stream, 412, "Precondition Failed", cancellationToken); return; }
            var removed = subscriptions.TryRemove(sid, out _);
            await SendAsync(stream, removed ? 200 : 412, removed ? "OK" : "Precondition Failed", "Content-Length: 0\r\n", null, cancellationToken);
            return;
        }
        var seconds = request.Header("TIMEOUT") is { } asked && asked.StartsWith("Second-", StringComparison.OrdinalIgnoreCase) && int.TryParse(asked[7..], NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? Math.Clamp(s, 60, 1800) : 1800;
        if (sid != null)
        {
            if (callback != null || nt != null) { await RespondAsync(stream, 400, "Bad Request", cancellationToken); return; }
            if (!subscriptions.TryGetValue(sid, out var known) || known.Service != service) { await RespondAsync(stream, 412, "Precondition Failed", cancellationToken); return; }
            known.Expires = DateTime.UtcNow.AddSeconds(seconds);
            await SendAsync(stream, 200, "OK", $"SID: {known.Id}\r\nTIMEOUT: Second-{seconds}\r\nContent-Length: 0\r\n", null, cancellationToken);
            return;
        }
        // The callback must be on the local network too, so a subscription can't make WBTunes send requests elsewhere.
        var target = Regex.Matches(callback ?? "", "<([^>]+)>").Select(m => Uri.TryCreate(m.Groups[1].Value, UriKind.Absolute, out var uri) ? uri : null)
            .FirstOrDefault(uri => uri is { Scheme: "http" } && IPAddress.TryParse(uri.Host, out var host) && LocalNetwork.IsAllowed(host, subnets));
        if (nt != "upnp:event" || target == null) { await RespondAsync(stream, 412, "Precondition Failed", cancellationToken); return; }
        var subscription = new Subscription("uuid:" + Guid.NewGuid().ToString("D"), service, target, DateTime.UtcNow.AddSeconds(seconds));
        subscriptions[subscription.Id] = subscription;
        await SendAsync(stream, 200, "OK", $"SID: {subscription.Id}\r\nTIMEOUT: Second-{seconds}\r\nContent-Length: 0\r\n", null, cancellationToken);
        await stream.FlushAsync(cancellationToken);
        _ = Task.Run(() => NotifyAsync(subscription, InitialEvent(service)));
    }

    IReadOnlyList<(string, string)> InitialEvent(string service) => service switch
    {
        "cd" => new[] { ("SystemUpdateID", catalog.UpdateId.ToString(CultureInfo.InvariantCulture)), ("ContainerUpdateIDs", "") },
        "cm" => new[] { ("SourceProtocolInfo", DlnaFormats.SourceProtocolInfo()), ("SinkProtocolInfo", ""), ("CurrentConnectionIDs", "0") },
        _ => new[] { ("AuthorizationGrantedUpdateID", "0"), ("AuthorizationDeniedUpdateID", "0"), ("ValidationSucceededUpdateID", "0"), ("ValidationRevokedUpdateID", "0") }
    };

    async Task NotifyAsync(Subscription subscription, IReadOnlyList<(string Name, string Value)> properties)
    {
        var body = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?><e:propertyset xmlns:e=\"urn:schemas-upnp-org:event-1-0\">");
        foreach (var (name, value) in properties) body.Append($"<e:property><{name}>{DidlWriter.Escape(value)}</{name}></e:property>");
        body.Append("</e:propertyset>");
        uint sequence;
        lock (subscription) sequence = subscription.Sequence++;
        using var message = new HttpRequestMessage(new HttpMethod("NOTIFY"), subscription.Callback) { Content = new StringContent(body.ToString(), Encoding.UTF8) };
        message.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("text/xml; charset=\"utf-8\"");
        message.Headers.TryAddWithoutValidation("NT", "upnp:event");
        message.Headers.TryAddWithoutValidation("NTS", "upnp:propchange");
        message.Headers.TryAddWithoutValidation("SID", subscription.Id);
        message.Headers.TryAddWithoutValidation("SEQ", sequence.ToString(CultureInfo.InvariantCulture));
        try { using var response = await EventClient.SendAsync(message, stopping.Token); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException) { Log($"Event to {subscription.Callback} failed: {ex.Message}"); }
    }

    // ---- Responses ----

    Task XmlAsync(Stream stream, string xml, bool headOnly, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(xml);
        return SendAsync(stream, 200, "OK", $"Content-Type: text/xml; charset=\"utf-8\"\r\nContent-Length: {bytes.Length}\r\n", headOnly ? null : bytes, cancellationToken);
    }

    Task RespondAsync(Stream stream, int status, string reason, CancellationToken cancellationToken, string extraHeaders = "")
    {
        var body = Encoding.UTF8.GetBytes(reason + "\n");
        return SendAsync(stream, status, reason, $"Content-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\n{extraHeaders}", body, cancellationToken);
    }

    /// <param name="headers">Each header line ends in CRLF; Content-Length is the caller's.</param>
    async Task SendAsync(Stream stream, int status, string reason, string headers, byte[]? body, CancellationToken cancellationToken)
    {
        var head = $"HTTP/1.1 {status.ToString(CultureInfo.InvariantCulture)} {reason}\r\nServer: {server}\r\nDate: {DateTime.UtcNow.ToString("R", CultureInfo.InvariantCulture)}\r\n{headers}Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.UTF8.GetBytes(head), cancellationToken);
        if (body != null) await stream.WriteAsync(body, cancellationToken);
    }
}
