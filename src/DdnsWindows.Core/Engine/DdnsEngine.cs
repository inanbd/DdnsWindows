using System.Net;
using DdnsWindows.Core.Models;
using DdnsWindows.Core.Network;
using DdnsWindows.Core.Providers;
using DdnsWindows.Core.Storage;
using Microsoft.Extensions.Logging;

namespace DdnsWindows.Core.Engine;

/// <param name="CheckAll">The user pressed "Check now": re-verify what can be read back and retry anything that failed.</param>
/// <param name="ForceRecordIds">Records the user asked to update: send them even if they seem current.</param>
public sealed record CycleRequest(bool CheckAll = false, params IReadOnlyList<Guid> ForceRecordIds)
{
    public CycleRequest Merge(CycleRequest other) =>
        new(CheckAll || other.CheckAll, [.. ForceRecordIds.Union(other.ForceRecordIds)]);
}

/// <summary>Detects the current addresses and updates the records that need it.</summary>
public sealed class DdnsEngine(
    ConfigStore config,
    StateStore state,
    ProviderRegistry providers,
    IAddressDetector detector,
    TimeProvider time,
    ILogger<DdnsEngine> logger)
{
    private static readonly TimeSpan LongestBackoff = TimeSpan.FromHours(1);
    private static readonly TimeSpan LaterDelay = TimeSpan.FromHours(6);
    private static readonly TimeSpan LongestProviderWait = TimeSpan.FromDays(1);

    private readonly SemaphoreSlim _cycle = new(1, 1);
    private volatile bool _checking;
    private volatile CheckTimes _times = new(null, null);

    public DateTimeOffset? LastCheck => _times.Last;

    public void SetNextCheck(DateTimeOffset next) => _times = _times with { Next = next };

    /// <summary>Runs one cycle. Returns false if no address could be detected, so the caller can try again sooner.</summary>
    public async Task<bool> RunCycleAsync(CycleRequest request, CancellationToken ct)
    {
        await _cycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _checking = true;
            var snapshot = config.Current;
            var addresses = new Dictionary<RecordType, IPAddress>();
            foreach (var type in Enum.GetValues<RecordType>())
            {
                var address = await DetectAsync(type, snapshot, ct).ConfigureAwait(false);
                if (address is not null)
                {
                    addresses[type] = address;
                }
            }

            foreach (var record in snapshot.Records.Where(r => r.Enabled))
            {
                foreach (var type in record.Types())
                {
                    if (addresses.TryGetValue(type, out var address))
                    {
                        await UpdateRecordAsync(record, type, address, request, ct).ConfigureAwait(false);
                    }
                }
            }

            _times = _times with { Last = time.GetUtcNow() };
            return addresses.Count > 0;
        }
        finally
        {
            _checking = false;
            _cycle.Release();
        }
    }

    /// <summary>
    /// The next time a failed record is due for a retry. Overdue retries are left out: the cycle that just ran
    /// skipped them because there is no address to send, so they have to wait for the next regular check.
    /// </summary>
    public DateTimeOffset? NextRetry()
    {
        var active = ActiveKeys();
        var now = time.GetUtcNow();
        return state.Read(s => s.Records
            .Where(r => active.Contains(r.Key) && !r.Value.Blocked && r.Value.RetryAt > now)
            .Min(r => r.Value.RetryAt));
    }

    /// <summary>Forgets the outcome of earlier updates after the user has changed a record or its account.</summary>
    public void Reset(IEnumerable<Guid> recordIds)
    {
        var keys = recordIds.SelectMany(id => Enum.GetValues<RecordType>().Select(t => ServiceState.Key(id, t))).ToList();
        state.Update(s =>
        {
            foreach (var key in keys)
            {
                s.Records.Remove(key);
            }
        });
    }

    public void Log(ActivityLevel level, string message)
    {
        logger.Log(level == ActivityLevel.Error ? LogLevel.Warning : LogLevel.Information, "{Message}", message);
        state.Update(s => s.Activity.Add(new ActivityEntry(time.GetUtcNow(), level, message)));
    }

    public IReadOnlyList<ActivityEntry> GetActivity() => state.Read(s => s.Activity.ToList());

    public StatusSnapshot GetStatus()
    {
        var snapshot = config.Current;
        var accounts = snapshot.Accounts.ToDictionary(a => a.Id);
        return state.Read(s => new StatusSnapshot
        {
            Version = AppInfo.Version,
            Checking = _checking,
            LastCheck = _times.Last,
            NextCheck = _times.Next,
            IPv4 = ToStatus(s.Addresses.GetValueOrDefault(RecordType.A)),
            IPv6 = ToStatus(s.Addresses.GetValueOrDefault(RecordType.AAAA)),
            Records = [.. snapshot.Records.Select(r =>
            {
                var account = accounts.GetValueOrDefault(r.AccountId);
                return new RecordStatus
                {
                    Id = r.Id,
                    Hostname = r.Hostname,
                    AccountName = account?.Name ?? "",
                    ProviderName = account is null ? "" : providers.Find(account.ProviderId)?.Info.Name ?? account.ProviderId,
                    Enabled = r.Enabled,
                    Types = [.. r.Types().Select(t => ToStatus(r, t, s.Records.GetValueOrDefault(ServiceState.Key(r.Id, t))))],
                };
            })],
        });
    }

    private static AddressStatus ToStatus(DetectedAddress? address) => new()
    {
        Address = address?.Address,
        ChangedAt = address?.ChangedAt,
        Error = address?.Error,
    };

    private static RecordTypeStatus ToStatus(RecordConfig record, RecordType type, RecordState? recordState) => new()
    {
        Type = type,
        Health = recordState switch
        {
            _ when !record.Enabled => RecordHealth.Disabled,
            { Blocked: true } => RecordHealth.Blocked,
            { Error: not null } => RecordHealth.Error,
            { ConfirmedAt: not null } => RecordHealth.Ok,
            _ => RecordHealth.Pending,
        },
        Address = recordState?.Address,
        ConfirmedAt = recordState?.ConfirmedAt,
        ChangedAt = recordState?.ChangedAt,
        RetryAt = recordState?.RetryAt,
        Error = recordState?.Error,
    };

    private async Task<IPAddress?> DetectAsync(RecordType type, AppConfig snapshot, CancellationToken ct)
    {
        var known = state.Read(s => s.Addresses.GetValueOrDefault(type)?.Address);
        var (address, problem) = await detector.DetectAsync(type, known is null ? null : IPAddress.Parse(known), snapshot.Settings, ct).ConfigureAwait(false);
        var text = address?.ToString();
        var family = type == RecordType.A ? "IPv4" : "IPv6";
        if (text is not null && text != known)
        {
            Log(ActivityLevel.Info, known is null ? $"Your public {family} address is {text}." : $"Your public {family} address changed from {known} to {text}.");
        }

        state.Update(s =>
        {
            if (!s.Addresses.TryGetValue(type, out var detected))
            {
                s.Addresses[type] = detected = new DetectedAddress();
            }

            if (text is null)
            {
                detected.Error = problem ?? $"No public {family} address was found.";
            }
            else
            {
                detected.Error = null;
                if (detected.Address != text)
                {
                    detected.Address = text;
                    detected.ChangedAt = time.GetUtcNow();
                }
            }
        });
        return address;
    }

    private async Task UpdateRecordAsync(RecordConfig record, RecordType type, IPAddress address, CycleRequest request, CancellationToken ct)
    {
        var account = config.Current.Accounts.FirstOrDefault(a => a.Id == record.AccountId);
        var provider = account is null ? null : providers.Find(account.ProviderId);
        if (account is null || provider is null)
        {
            return;
        }

        var due = state.Read(s => IsDue(s.For(record.Id, type), record, address, provider.Info, request));
        if (!due)
        {
            return;
        }

        try
        {
            var settings = new ProviderSettings(config.Unprotect(account));
            var result = await provider.UpdateAsync(settings, new RecordTarget(record.Hostname, type, address, record.CreateIfMissing), ct).ConfigureAwait(false);
            RecordSuccess(record, type, address, result);
        }
        catch (ProviderException e)
        {
            RecordFailure(record, type, e);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A bug or an unforeseen response in one provider must not stop the other records from updating.
            logger.LogError(e, "Unexpected error while updating {Hostname}", record.Hostname);
            RecordFailure(record, type, new ProviderException($"Unexpected error: {e.GetType().Name}.", RetryPolicy.Soon));
        }
    }

    private bool IsDue(RecordState recordState, RecordConfig record, IPAddress address, ProviderInfo provider, CycleRequest request)
    {
        var now = time.GetUtcNow();
        var waiting = recordState.RetryAt > now;
        if (waiting && recordState.RetryIsMandatory)
        {
            return false;
        }

        if (request.ForceRecordIds.Contains(record.Id))
        {
            return true;
        }

        if (request.CheckAll && (provider.HasRecordApi || recordState.Error is not null))
        {
            return true;
        }

        return !recordState.Blocked
            && !waiting
            && (recordState.Address != address.ToString()
                || recordState.Error is not null
                || recordState.ConfirmedAt is null
                || now - recordState.ConfirmedAt >= provider.RecheckInterval);
    }

    private void RecordSuccess(RecordConfig record, RecordType type, IPAddress address, UpdateResult result)
    {
        if (!IsStillCurrent(record))
        {
            return;
        }

        var recovered = false;
        state.Update(s =>
        {
            var recordState = s.For(record.Id, type);
            var now = time.GetUtcNow();
            recovered = recordState.Error is not null;
            if (recordState.Address != address.ToString() || result != UpdateResult.AlreadyCurrent)
            {
                recordState.ChangedAt = now;
            }

            recordState.Address = address.ToString();
            recordState.ConfirmedAt = now;
            recordState.Error = null;
            recordState.Failures = 0;
            recordState.RetryAt = null;
            recordState.RetryIsMandatory = false;
            recordState.Blocked = false;
        });

        switch (result)
        {
            case UpdateResult.Created:
                Log(ActivityLevel.Success, $"Created the {type} record for {record.Hostname} with {address}.");
                break;
            case UpdateResult.Updated:
                Log(ActivityLevel.Success, $"Updated {record.Hostname} ({type}) to {address}.");
                break;
            case UpdateResult.AlreadyCurrent when recovered:
                Log(ActivityLevel.Success, $"{record.Hostname} ({type}) is working again and already points to {address}.");
                break;
        }
    }

    private void RecordFailure(RecordConfig record, RecordType type, ProviderException error)
    {
        if (!IsStillCurrent(record))
        {
            return;
        }

        var isNew = false;
        state.Update(s =>
        {
            var recordState = s.For(record.Id, type);
            isNew = recordState.Error != error.Message;
            recordState.Error = error.Message;
            recordState.Failures++;
            recordState.Blocked = error.Retry == RetryPolicy.AfterUserAction;

            var delay = error.Retry == RetryPolicy.Later ? LaterDelay : Backoff(recordState.Failures);
            var mandatory = error.RetryAfter is { } wait ? (wait < LongestProviderWait ? wait : LongestProviderWait) : (TimeSpan?)null;
            recordState.RetryIsMandatory = mandatory is not null;
            recordState.RetryAt = recordState.Blocked ? null : time.GetUtcNow() + (mandatory > delay ? mandatory.Value : delay);
        });

        // Repeats of the same failure would bury everything else.
        if (isNew)
        {
            Log(ActivityLevel.Error, $"{record.Hostname} ({type}) was not updated: {error.Message}");
        }
    }

    /// <summary>False if the user changed or deleted the record while its update was in progress.</summary>
    private bool IsStillCurrent(RecordConfig record) => config.Current.Records.Contains(record);

    private HashSet<string> ActiveKeys() =>
        [.. config.Current.Records.Where(r => r.Enabled).SelectMany(r => r.Types().Select(t => ServiceState.Key(r.Id, t)))];

    private static TimeSpan Backoff(int failures)
    {
        var delay = TimeSpan.FromMinutes(Math.Pow(2, Math.Min(failures - 1, 10)));
        return delay < LongestBackoff ? delay : LongestBackoff;
    }

    private sealed record CheckTimes(DateTimeOffset? Last, DateTimeOffset? Next);
}
