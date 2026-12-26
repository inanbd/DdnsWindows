namespace DdnsWindows.Core.Models;

public enum RecordHealth
{
    Disabled,
    Pending,
    Ok,

    /// <summary>The last update failed and will be retried.</summary>
    Error,

    /// <summary>The provider rejected the update in a way that will not fix itself, so updates are paused.</summary>
    Blocked,
}

public sealed record StatusSnapshot
{
    public string Version { get; init; } = "";
    public bool CanManage { get; init; }
    public bool Checking { get; init; }
    public DateTimeOffset? LastCheck { get; init; }
    public DateTimeOffset? NextCheck { get; init; }
    public AddressStatus IPv4 { get; init; } = new();
    public AddressStatus IPv6 { get; init; } = new();
    public IReadOnlyList<RecordStatus> Records { get; init; } = [];
}

public sealed record AddressStatus
{
    /// <summary>The most recently detected address. It may be stale if <see cref="Error"/> is set.</summary>
    public string? Address { get; init; }
    public DateTimeOffset? ChangedAt { get; init; }
    public string? Error { get; init; }
}

public sealed record RecordStatus
{
    public Guid Id { get; init; }
    public string Hostname { get; init; } = "";
    public string AccountName { get; init; } = "";
    public string ProviderName { get; init; } = "";
    public bool Enabled { get; init; }
    public IReadOnlyList<RecordTypeStatus> Types { get; init; } = [];
}

public sealed record RecordTypeStatus
{
    public RecordType Type { get; init; }
    public RecordHealth Health { get; init; }
    public string? Address { get; init; }
    public DateTimeOffset? ConfirmedAt { get; init; }
    public DateTimeOffset? ChangedAt { get; init; }
    public DateTimeOffset? RetryAt { get; init; }
    public string? Error { get; init; }
}

public enum ActivityLevel
{
    Info,
    Success,
    Error,
}

public sealed record ActivityEntry(DateTimeOffset Time, ActivityLevel Level, string Message);
