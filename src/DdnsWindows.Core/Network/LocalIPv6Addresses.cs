using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;

namespace DdnsWindows.Core.Network;

public interface ILocalIPv6Addresses
{
    IReadOnlyList<LocalAddress> GetAll();
}

/// <param name="IsTemporary">A privacy address that Windows replaces about once a day.</param>
/// <param name="IsUsable">False while the address is still being checked for duplicates, or is being retired.</param>
/// <param name="HasGateway">Whether its network adapter has an IPv6 route to the internet.</param>
public sealed record LocalAddress(IPAddress Address, bool IsTemporary, bool IsUsable, bool HasGateway);

[SupportedOSPlatform("windows")]
public sealed class WindowsIPv6Addresses : ILocalIPv6Addresses
{
    public IReadOnlyList<LocalAddress> GetAll()
    {
        var found = new List<LocalAddress>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up
                || adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            var properties = adapter.GetIPProperties();
            var hasGateway = properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetworkV6);
            foreach (var unicast in properties.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily == AddressFamily.InterNetworkV6)
                {
                    found.Add(new LocalAddress(
                        unicast.Address,
                        // Windows reports its temporary addresses with this combination of origins.
                        IsTemporary: unicast.PrefixOrigin == PrefixOrigin.RouterAdvertisement && unicast.SuffixOrigin == SuffixOrigin.Random,
                        IsUsable: unicast.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred,
                        hasGateway));
                }
            }
        }

        return found;
    }
}
