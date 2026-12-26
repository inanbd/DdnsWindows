using System.Net;
using System.Net.Sockets;
using DdnsWindows.Core.Models;

namespace DdnsWindows.Core.Network;

public static class AddressRules
{
    private static readonly IPNetwork[] NonPublic =
    [
        .. new[]
        {
            "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12",
            "192.0.0.0/24", "192.0.2.0/24", "192.168.0.0/16", "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24",
            "224.0.0.0/3", "2001:db8::/32", "2002::/16", "2001::/32",
        }.Select(s => IPNetwork.Parse(s)),
    ];

    private static readonly IPNetwork GlobalIPv6 = IPNetwork.Parse("2000::/3");

    public static AddressFamily Family(RecordType type) =>
        type == RecordType.A ? AddressFamily.InterNetwork : AddressFamily.InterNetworkV6;

    /// <summary>
    /// Whether an address can be published for others to reach. Private, shared (carrier NAT), documentation
    /// and tunnel (6to4, Teredo) ranges cannot.
    /// </summary>
    public static bool IsPublic(IPAddress address) =>
        !NonPublic.Any(n => n.Contains(address))
        && (address.AddressFamily == AddressFamily.InterNetwork || GlobalIPv6.Contains(address));
}
