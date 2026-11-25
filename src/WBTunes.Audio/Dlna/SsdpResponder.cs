using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace WBTunes.Audio.Dlna;

/// <summary>SSDP messages: what WBTunes answers a search with and announces.</summary>
public static class Ssdp
{
    public static readonly IPAddress Group = IPAddress.Parse("239.255.255.250");
    public const int Port = 1900;
    /// <summary>How long, in seconds, clients may remember an announcement.</summary>
    public const int MaxAge = 1800;
    public const string DeviceType = "urn:schemas-upnp-org:device:MediaServer:1";
    public const string ContentDirectoryType = "urn:schemas-upnp-org:service:ContentDirectory:1";
    public const string ConnectionManagerType = "urn:schemas-upnp-org:service:ConnectionManager:1";
    public const string RegistrarType = "urn:microsoft.com:service:X_MS_MediaReceiverRegistrar:1";

    /// <summary>Each notification type the server announces, with its unique service name.</summary>
    public static IReadOnlyList<(string Type, string Usn)> Types(Guid deviceId)
    {
        var udn = Udn(deviceId);
        return new[] { ("upnp:rootdevice", udn + "::upnp:rootdevice"), (udn, udn) }
            .Concat(new[] { DeviceType, ContentDirectoryType, ConnectionManagerType, RegistrarType }.Select(type => (type, udn + "::" + type))).ToArray();
    }

    public static string Udn(Guid deviceId) => "uuid:" + deviceId.ToString("D");

    /// <summary>The search target and wait of an M-SEARCH, or null when the message is something else.</summary>
    public static (string Target, int Mx)? ParseSearch(string message)
    {
        var lines = message.Split("\r\n");
        if (!lines[0].Trim().Equals("M-SEARCH * HTTP/1.1", StringComparison.OrdinalIgnoreCase)) return null;
        string? Header(string name) => lines.Skip(1).Select(line => line.Split(':', 2)).FirstOrDefault(pair => pair.Length == 2 && pair[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))?[1].Trim();
        if (Header("MAN")?.Trim('"') != "ssdp:discover" || Header("ST") is not { Length: > 0 } target) return null;
        var mx = int.TryParse(Header("MX"), NumberStyles.None, CultureInfo.InvariantCulture, out var wait) ? Math.Clamp(wait, 0, 5) : 1;
        return (target, mx);
    }

    /// <summary>The (ST, USN) pairs a search target asks for: everything for ssdp:all, otherwise the type it names. A search for an
    /// earlier version of a type WBTunes offers is answered with that version, as UPnP asks.</summary>
    public static IReadOnlyList<(string Target, string Usn)> Matches(string target, Guid deviceId)
    {
        var types = Types(deviceId);
        if (target == "ssdp:all") return types;
        foreach (var (type, usn) in types)
        {
            if (type.Equals(target, StringComparison.OrdinalIgnoreCase)) return new[] { (type, usn) };
            var colon = type.LastIndexOf(':');
            if (colon > 0 && type.StartsWith("urn:", StringComparison.Ordinal) && target.StartsWith(type[..(colon + 1)], StringComparison.OrdinalIgnoreCase)
                && int.TryParse(target[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var asked) && asked >= 1
                && int.TryParse(type[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var offered) && asked <= offered)
                return new[] { (target, usn[..^type.Length] + target) };
        }
        return Array.Empty<(string, string)>();
    }

    public static string SearchResponse(string target, string usn, string location, string server, DateTime utcNow) =>
        "HTTP/1.1 200 OK\r\n" +
        $"CACHE-CONTROL: max-age={MaxAge}\r\n" +
        $"DATE: {utcNow.ToString("R", CultureInfo.InvariantCulture)}\r\n" +
        "EXT:\r\n" +
        $"LOCATION: {location}\r\n" +
        $"SERVER: {server}\r\n" +
        $"ST: {target}\r\n" +
        $"USN: {usn}\r\n" +
        "Content-Length: 0\r\n\r\n";

    public static string Notify(string type, string usn, string? location, string server, bool alive) =>
        "NOTIFY * HTTP/1.1\r\n" +
        $"HOST: {Group}:{Port}\r\n" +
        (alive ? $"CACHE-CONTROL: max-age={MaxAge}\r\nLOCATION: {location}\r\nSERVER: {server}\r\n" : "") +
        $"NT: {type}\r\n" +
        $"NTS: {(alive ? "ssdp:alive" : "ssdp:byebye")}\r\n" +
        $"USN: {usn}\r\n" +
        "Content-Length: 0\r\n\r\n";
}

/// <summary>
/// Answers SSDP searches and announces the media server on each private network adapter. It listens on UDP 1900 with address reuse,
/// since Windows' own SSDP service holds that port too, and answers only senders on a local subnet, with a LOCATION on that subnet.
/// </summary>
sealed class SsdpResponder : IDisposable
{
    readonly Guid deviceId;
    readonly Func<IPAddress, string> location;
    readonly string server;
    readonly Action<string>? log;
    readonly CancellationTokenSource stopping = new();
    IReadOnlyList<LocalSubnet> subnets;
    Socket? listener;
    readonly List<(LocalSubnet Subnet, Socket Socket)> senders = new();

    /// <param name="location">The description URL for a local address of this computer.</param>
    public SsdpResponder(Guid deviceId, IReadOnlyList<LocalSubnet> subnets, Func<IPAddress, string> location, string server, Action<string>? log)
    {
        this.deviceId = deviceId; this.subnets = subnets; this.location = location; this.server = server; this.log = log;
    }

    /// <summary>Opens the sockets. Throws <see cref="SocketException"/> if UDP 1900 can't be used.</summary>
    public void Start()
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = false };
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.Bind(new IPEndPoint(IPAddress.Any, Ssdp.Port));
            foreach (var subnet in subnets)
            {
                try { socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Ssdp.Group, subnet.Address)); }
                catch (SocketException ex) { log?.Invoke($"SSDP: couldn't join the multicast group on {subnet.Address} ({subnet.InterfaceName}): {ex.Message}"); continue; }
                var sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                try
                {
                    sender.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, subnet.Address.GetAddressBytes());
                    sender.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 4);
                    sender.Bind(new IPEndPoint(subnet.Address, 0));
                    senders.Add((subnet, sender));
                }
                catch (SocketException ex) { sender.Dispose(); log?.Invoke($"SSDP: can't announce on {subnet.Address}: {ex.Message}"); }
            }
        }
        catch { socket.Dispose(); foreach (var (_, sender) in senders) sender.Dispose(); senders.Clear(); throw; }
        listener = socket;
        _ = ListenAsync(socket, stopping.Token);
        _ = AnnounceLoopAsync(stopping.Token);
    }

    async Task ListenAsync(Socket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        while (!cancellationToken.IsCancellationRequested)
        {
            SocketReceiveFromResult received;
            try { received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), cancellationToken); }
            catch (Exception) when (cancellationToken.IsCancellationRequested) { return; }
            catch (SocketException) { continue; }
            catch (ObjectDisposedException) { return; }
            if (received.RemoteEndPoint is not IPEndPoint from || !LocalNetwork.IsAllowed(from.Address, subnets)) continue;
            if (Ssdp.ParseSearch(Encoding.UTF8.GetString(buffer, 0, received.ReceivedBytes)) is not { } search) continue;
            var matches = Ssdp.Matches(search.Target, deviceId);
            if (matches.Count == 0 || LocalNetwork.AddressFacing(from.Address, subnets) is not { } local) continue;
            // Windows searches from this computer every few seconds; only other devices' searches are worth logging.
            if (!subnets.Any(s => s.Address.Equals(from.Address))) log?.Invoke($"SSDP search from {from}: {search.Target}");
            _ = RespondAsync(socket, from, matches, location(local), search.Mx, cancellationToken);
        }
    }

    static readonly Random Jitter = new();
    async Task RespondAsync(Socket socket, IPEndPoint to, IReadOnlyList<(string Target, string Usn)> matches, string description, int mx, CancellationToken cancellationToken)
    {
        try
        {
            // UPnP asks for a random wait up to MX so a network's servers don't all answer at once; a second is plenty here.
            int wait; lock (Jitter) wait = Jitter.Next(0, Math.Min(mx, 1) * 1000 + 1);
            await Task.Delay(wait, cancellationToken);
            foreach (var (target, usn) in matches)
                await socket.SendToAsync(Encoding.ASCII.GetBytes(Ssdp.SearchResponse(target, usn, description, server, DateTime.UtcNow)), SocketFlags.None, to, cancellationToken);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    async Task AnnounceLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Three times at the start, as UDP can lose one, then often enough that a client's cache never runs out.
            for (var i = 0; i < 3; i++) { Announce(alive: true); await Task.Delay(TimeSpan.FromSeconds(1 + i), cancellationToken); }
            while (true) { await Task.Delay(TimeSpan.FromMinutes(5), cancellationToken); Announce(alive: true); }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Sends ssdp:alive (or ssdp:byebye) for every type on every adapter.</summary>
    public void Announce(bool alive)
    {
        var target = new IPEndPoint(Ssdp.Group, Ssdp.Port);
        foreach (var (subnet, socket) in senders)
        {
            var description = location(subnet.Address);
            foreach (var (type, usn) in Ssdp.Types(deviceId))
            {
                try { socket.SendTo(Encoding.ASCII.GetBytes(Ssdp.Notify(type, usn, description, server, alive)), target); }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { log?.Invoke($"SSDP: announcing on {subnet.Address} failed: {ex.Message}"); break; }
            }
        }
    }

    /// <summary>Says goodbye on every adapter and closes the sockets.</summary>
    public void Dispose()
    {
        if (stopping.IsCancellationRequested) return;
        stopping.Cancel();
        Announce(alive: false);
        listener?.Dispose(); listener = null;
        foreach (var (_, socket) in senders) socket.Dispose();
        senders.Clear();
    }
}
