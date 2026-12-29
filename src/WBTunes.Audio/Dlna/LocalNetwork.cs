using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace WBTunes.Audio.Dlna;

/// <summary>An IPv4 address of this computer and the subnet it is on. <see cref="Virtual"/> marks an adapter for virtual machines or WSL.</summary>
public sealed record LocalSubnet(IPAddress Address, IPAddress Mask, int InterfaceIndex, string InterfaceName, bool Virtual = false)
{
    public bool Contains(IPAddress address) => LocalNetwork.SameSubnet(Address, address, Mask);
}

/// <summary>Which addresses count as this computer's local network. DLNA has no sign-in, so the media server answers only these.</summary>
public static class LocalNetwork
{
    /// <summary>Where Home Sharing and the media server listen: the whole network. The checks set this computer only, because Windows
    /// Firewall asks the person at the screen about each new program that others could reach.</summary>
    public static IPAddress ListenOn { get; set; } = IPAddress.Any;

    /// <summary>The private IPv4 addresses of the network adapters that are up and can multicast. Loopback, tunnels such as Tailscale,
    /// and public or carrier-grade addresses are left out.</summary>
    public static IReadOnlyList<LocalSubnet> PrivateSubnets()
    {
        var subnets = new List<LocalSubnet>();
        NetworkInterface[] adapters;
        try { adapters = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { return subnets; }
        foreach (var adapter in adapters)
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel || !adapter.SupportsMulticast) continue;
            IPInterfaceProperties properties; int index;
            try { properties = adapter.GetIPProperties(); index = properties.GetIPv4Properties()?.Index ?? -1; }
            catch (NetworkInformationException) { continue; }
            if (index < 0) continue;
            foreach (var unicast in properties.UnicastAddresses)
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(unicast.Address) && unicast.IPv4Mask is { } mask && !mask.Equals(IPAddress.Any))
                    subnets.Add(new LocalSubnet(unicast.Address, mask, index, adapter.Name, IsVirtualAdapter(adapter.Name, adapter.Description)));
        }
        return subnets;
    }

    /// <summary>Hyper-V and WSL switches, and VirtualBox and VMware host adapters: networks inside this computer, not the home network.</summary>
    public static bool IsVirtualAdapter(string name, string description) =>
        name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase)
        || new[] { "Hyper-V", "VirtualBox", "VMware", "Virtual Ethernet" }.Any(word => description.Contains(word, StringComparison.OrdinalIgnoreCase));

    /// <summary>The subnets to announce on and answer searches from: the real adapters, or every one when there are no others. Announcing on
    /// virtual switches too made Windows see the server at several addresses and read its description again every few seconds.</summary>
    public static IReadOnlyList<LocalSubnet> ForDiscovery(IReadOnlyList<LocalSubnet> subnets) =>
        subnets.Any(s => !s.Virtual) ? subnets.Where(s => !s.Virtual).ToList() : subnets;

    /// <summary>10/8, 172.16/12 and 192.168/16.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168;
    }

    public static bool SameSubnet(IPAddress a, IPAddress b, IPAddress mask)
    {
        a = Normalize(a); b = Normalize(b);
        if (a.AddressFamily != AddressFamily.InterNetwork || b.AddressFamily != AddressFamily.InterNetwork || mask.AddressFamily != AddressFamily.InterNetwork) return false;
        var x = a.GetAddressBytes(); var y = b.GetAddressBytes(); var m = mask.GetAddressBytes();
        for (var i = 0; i < 4; i++) if ((x[i] & m[i]) != (y[i] & m[i])) return false;
        return true;
    }

    /// <summary>Whether a client may use the server: this computer itself, or an address on one of <paramref name="subnets"/>.</summary>
    public static bool IsAllowed(IPAddress remote, IEnumerable<LocalSubnet> subnets)
    {
        remote = Normalize(remote);
        return IPAddress.IsLoopback(remote) || subnets.Any(subnet => subnet.Contains(remote));
    }

    /// <summary>This computer's address on the subnet <paramref name="remote"/> is on: the one to tell it to connect to.</summary>
    public static IPAddress? AddressFacing(IPAddress remote, IEnumerable<LocalSubnet> subnets)
    {
        remote = Normalize(remote);
        if (IPAddress.IsLoopback(remote)) return IPAddress.Loopback;
        return subnets.FirstOrDefault(subnet => subnet.Contains(remote))?.Address;
    }

    public static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
