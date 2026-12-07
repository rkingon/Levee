using System.Net;
using System.Net.Sockets;

namespace Levee;

/// <summary>
/// The addresses a tenant's endpoint may not reach, one table for an IP literal as it's saved and for every address its host
/// resolves to as it connects: what a tenant could point the platform at to reach what's behind it.
/// </summary>
internal static class EndpointAddresses
{
    private static readonly (IPAddress Network, int Bits, string Why)[] Refused =
    [
        (IPAddress.Parse("0.0.0.0"), 8, "unspecified"),
        (IPAddress.Parse("10.0.0.0"), 8, "private"),
        (IPAddress.Parse("100.64.0.0"), 10, "shared (CGNAT)"),
        (IPAddress.Parse("127.0.0.0"), 8, "loopback"),
        (IPAddress.Parse("169.254.0.0"), 16, "link-local (the cloud's metadata)"),
        (IPAddress.Parse("172.16.0.0"), 12, "private"),
        (IPAddress.Parse("192.168.0.0"), 16, "private"),
        (IPAddress.Parse("224.0.0.0"), 4, "multicast"),
        (IPAddress.Parse("240.0.0.0"), 4, "reserved"),
        (IPAddress.Parse("::"), 128, "unspecified"),
        (IPAddress.Parse("::1"), 128, "loopback"),
        // An IPv6 form of an IPv4 address reaches whatever it embeds, or a translator that does: refused whatever that is.
        (IPAddress.Parse("::ffff:0:0"), 96, "an IPv4 address as IPv6 (mapped)"),
        (IPAddress.Parse("::ffff:0:0:0"), 96, "an IPv4 address as IPv6 (translated)"),
        (IPAddress.Parse("::"), 96, "an IPv4 address as IPv6 (compatible)"),
        (IPAddress.Parse("64:ff9b::"), 96, "an IPv4 address as IPv6 (NAT64)"),
        (IPAddress.Parse("64:ff9b:1::"), 48, "an IPv4 address as IPv6 (local NAT64)"),
        (IPAddress.Parse("2002::"), 16, "an IPv4 address as IPv6 (6to4)"),
        (IPAddress.Parse("2001::"), 32, "an IPv4 address as IPv6 (Teredo)"),
        (IPAddress.Parse("fc00::"), 7, "unique-local (the cloud's metadata)"),
        (IPAddress.Parse("fe80::"), 10, "link-local"),
        (IPAddress.Parse("fec0::"), 10, "site-local"),
        (IPAddress.Parse("ff00::"), 8, "multicast"),
    ];

    /// <summary>Why <paramref name="address"/> is refused, or null where a tenant's endpoint may reach it; loopback only where <paramref name="loopback"/>.</summary>
    public static string? Why(IPAddress address, bool loopback = false)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (loopback && IPAddress.IsLoopback(address) && !address.IsIPv4MappedToIPv6)
        {
            return null;
        }
        var bytes = address.GetAddressBytes();
        foreach (var (network, bits, why) in Refused)
        {
            if (network.AddressFamily == address.AddressFamily && Within(bytes, network.GetAddressBytes(), bits))
            {
                return why;
            }
        }
        return address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6 ? null : "not an IP address";
    }

    private static bool Within(byte[] address, byte[] network, int bits)
    {
        for (var i = 0; i < bits / 8; i++)
        {
            if (address[i] != network[i])
            {
                return false;
            }
        }
        var rest = bits % 8;
        return rest == 0 || (address[bits / 8] & (byte)(0xff << (8 - rest))) == (network[bits / 8] & (byte)(0xff << (8 - rest)));
    }
}
