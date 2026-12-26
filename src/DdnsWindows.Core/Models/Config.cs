namespace DdnsWindows.Core.Models;

public enum RecordType
{
    /// <summary>An IPv4 address record.</summary>
    A,

    /// <summary>An IPv6 address record.</summary>
    AAAA,
}

public enum IPv6Source
{
    /// <summary>Use this computer's own stable address, ignoring the temporary privacy addresses Windows rotates.</summary>
    ThisComputer,

    /// <summary>Use whichever address outgoing connections come from.</summary>
    Internet,
}

public sealed record AppConfig
{
    public IReadOnlyList<AccountConfig> Accounts { get; init; } = [];
    public IReadOnlyList<RecordConfig> Records { get; init; } = [];
    public AppSettings Settings { get; init; } = new();
}

public sealed record AppSettings
{
    public const int MinIntervalMinutes = 1;
    public const int MaxIntervalMinutes = 1440;

    public int IntervalMinutes { get; init; } = 5;
    public IPv6Source IPv6Source { get; init; } = IPv6Source.ThisComputer;
}

/// <summary>Credentials and options for one DNS provider login.</summary>
public sealed record AccountConfig
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string ProviderId { get; init; }
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    /// <summary>Secret fields, encrypted by <see cref="Storage.ISecretProtector"/>.</summary>
    public IReadOnlyDictionary<string, string> ProtectedSecrets { get; init; } = new Dictionary<string, string>();
}

/// <summary>A hostname to keep pointed at this computer's address.</summary>
public sealed record RecordConfig
{
    public Guid Id { get; init; }
    public Guid AccountId { get; init; }
    public string Hostname { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public bool UpdateIPv4 { get; init; } = true;
    public bool UpdateIPv6 { get; init; }

    /// <summary>Create the DNS record if it does not exist yet, where the provider allows it.</summary>
    public bool CreateIfMissing { get; init; }

    public IEnumerable<RecordType> Types()
    {
        if (UpdateIPv4)
        {
            yield return RecordType.A;
        }

        if (UpdateIPv6)
        {
            yield return RecordType.AAAA;
        }
    }
}
