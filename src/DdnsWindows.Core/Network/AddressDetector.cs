using System.Net;
using System.Net.NetworkInformation;
using DdnsWindows.Core.Models;
using Microsoft.Extensions.Logging;

namespace DdnsWindows.Core.Network;

public interface IAddressDetector
{
    /// <summary>Finds the address to publish.</summary>
    Task<Detection> DetectAsync(RecordType type, IPAddress? lastKnown, AppSettings settings, CancellationToken ct);
}

/// <param name="Address">The address, or null if there is none or it cannot be determined.</param>
/// <param name="Problem">Why there is no address, if more is known than that none was found.</param>
public sealed record Detection(IPAddress? Address, string? Problem = null);

public sealed class AddressDetector(WebAddressDetector web, ILocalIPv6Addresses local, ILogger<AddressDetector> logger) : IAddressDetector
{
    public async Task<Detection> DetectAsync(RecordType type, IPAddress? lastKnown, AppSettings settings, CancellationToken ct)
    {
        if (type == RecordType.AAAA && settings.IPv6Source == IPv6Source.ThisComputer
            && ChooseStable(GetLocal(), lastKnown) is { } stable)
        {
            return new Detection(stable);
        }

        return await web.DetectAsync(type, lastKnown, ct).ConfigureAwait(false);
    }

    private IReadOnlyList<LocalAddress> GetLocal()
    {
        try
        {
            return local.GetAll();
        }
        catch (NetworkInformationException e)
        {
            // Happens when an adapter disappears while it is being read. Web services can still tell the address.
            logger.LogDebug("The network adapters could not be read: {Error}", e.Message);
            return [];
        }
    }

    /// <summary>Picks a stable public address, keeping the current one while it remains valid.</summary>
    internal static IPAddress? ChooseStable(IEnumerable<LocalAddress> addresses, IPAddress? lastKnown)
    {
        var candidates = addresses
            .Where(a => a is { IsTemporary: false, IsUsable: true, HasGateway: true } && AddressRules.IsPublic(a.Address))
            .Select(a => new IPAddress(a.Address.GetAddressBytes())) // Drops the scope ID.
            .ToList();
        return candidates.Find(a => a.Equals(lastKnown)) ?? candidates.FirstOrDefault();
    }
}
