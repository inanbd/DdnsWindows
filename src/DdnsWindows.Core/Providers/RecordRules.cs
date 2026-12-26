using System.Net;

namespace DdnsWindows.Core.Providers;

/// <summary>Rules shared by the providers that can read records back.</summary>
internal static class RecordRules
{
    /// <summary>Compares parsed addresses, because one IPv6 address can be written in several ways.</summary>
    public static bool IsSameAddress(string? recordValue, IPAddress address) =>
        IPAddress.TryParse(recordValue, out var parsed) && parsed.Equals(address);

    public static void RequireCreateAllowed(RecordTarget target)
    {
        if (!target.CreateIfMissing)
        {
            throw new ProviderException(
                $"There is no {target.Type} record for {target.Hostname}. Add it at your provider, or turn on \"Create the record if it is missing\".",
                RetryPolicy.Later);
        }
    }

    /// <summary>Changing one of several records would break a setup that is deliberately load balanced.</summary>
    public static ProviderException MultipleRecords(RecordTarget target) => new(
        $"{target.Hostname} has more than one {target.Type} value. Leave only one so it is clear which to update.",
        RetryPolicy.Later);
}
