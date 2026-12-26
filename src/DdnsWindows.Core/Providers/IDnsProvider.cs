using System.Net;
using DdnsWindows.Core.Models;

namespace DdnsWindows.Core.Providers;

public interface IDnsProvider
{
    ProviderInfo Info { get; }

    /// <summary>Points one record at an address. Throws <see cref="ProviderException"/> on failure.</summary>
    Task<UpdateResult> UpdateAsync(ProviderSettings settings, RecordTarget target, CancellationToken ct);

    /// <summary>Lists existing A and AAAA records. Only called when <see cref="ProviderInfo.HasRecordApi"/> is set.</summary>
    Task<IReadOnlyList<RemoteRecord>> ListRecordsAsync(ProviderSettings settings, CancellationToken ct) =>
        throw new NotSupportedException();

    /// <summary>Checks account settings before they are saved. Returns a message for the user, or null if valid.</summary>
    string? Validate(ProviderSettings settings) => ProviderSettings.FindMissingField(Info, settings);

    /// <summary>Cleans up a hostname typed by the user. Throws <see cref="FormatException"/> if it cannot be used.</summary>
    string NormalizeHostname(string hostname, ProviderSettings settings) => Hostnames.Normalize(hostname);
}

public sealed record RecordTarget(string Hostname, RecordType Type, IPAddress Address, bool CreateIfMissing);

public enum UpdateResult
{
    Updated,
    Created,
    AlreadyCurrent,
}

public sealed record RemoteRecord(string Hostname, RecordType Type, string Address);

/// <summary>The field values of an account, with secrets decrypted.</summary>
public sealed class ProviderSettings(IReadOnlyDictionary<string, string> values)
{
    public string this[string key] => values.GetValueOrDefault(key, "").Trim();

    public bool Has(string key) => this[key].Length > 0;

    internal static string? FindMissingField(ProviderInfo info, ProviderSettings settings)
    {
        var missing = info.Fields.FirstOrDefault(f => f.Required && !settings.Has(f.Key));
        return missing is null ? null : $"{missing.Label} is required.";
    }
}

public enum RetryPolicy
{
    /// <summary>Probably temporary: retry soon, backing off.</summary>
    Soon,

    /// <summary>Probably a configuration problem, but checking again now and then is harmless.</summary>
    Later,

    /// <summary>Stop until the user changes something. The provider may block clients that keep trying.</summary>
    AfterUserAction,
}

public sealed class ProviderException(string message, RetryPolicy retry, TimeSpan? retryAfter = null, Exception? inner = null)
    : Exception(message, inner)
{
    public RetryPolicy Retry { get; } = retry;

    /// <summary>A minimum wait demanded by the provider. It is honoured even for manual updates.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
