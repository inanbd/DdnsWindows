using System.Text.Json;
using DdnsWindows.Core.Engine;
using DdnsWindows.Core.Models;
using DdnsWindows.Core.Providers;
using DdnsWindows.Core.Storage;

namespace DdnsWindows.Core.Ipc;

/// <summary>Carries out requests from the desktop app. Everything it receives is checked here, not only in the UI.</summary>
public sealed class IpcHandler(ConfigStore config, DdnsEngine engine, UpdateScheduler scheduler, ProviderRegistry providers)
{
    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(60);

    public async Task<object?> HandleAsync(IpcRequest request, ClientAccess access, CancellationToken ct)
    {
        switch (request.Method)
        {
            case IpcMethods.GetStatus:
                return engine.GetStatus() with { CanManage = access == ClientAccess.Manage };
            case IpcMethods.GetActivity:
                return engine.GetActivity();
            case IpcMethods.CheckNow:
                scheduler.Trigger(new CycleRequest(CheckAll: true));
                return null;
        }

        if (access != ClientAccess.Manage)
        {
            throw new IpcException("Only administrators of this computer can view or change the configuration.");
        }

        switch (request.Method)
        {
            case IpcMethods.GetConfig:
                return GetConfig();
            case IpcMethods.UpdateRecord:
                scheduler.Trigger(new CycleRequest(false, Read<Guid>(request)));
                return null;
            case IpcMethods.SaveAccount:
                return SaveAccount(Read<AccountView>(request));
            case IpcMethods.DeleteAccount:
                DeleteAccount(Read<Guid>(request));
                return null;
            case IpcMethods.ListRecords:
                return await ListRecordsAsync(Read<AccountView>(request), ct).ConfigureAwait(false);
            case IpcMethods.SaveRecord:
                return SaveRecord(Read<RecordConfig>(request));
            case IpcMethods.DeleteRecord:
                DeleteRecord(Read<Guid>(request));
                return null;
            case IpcMethods.SaveSettings:
                SaveSettings(Read<AppSettings>(request));
                return null;
            default:
                throw new IpcException("The service does not know this request. Make sure the app and the service are the same version.");
        }
    }

    private ConfigView GetConfig()
    {
        var current = config.Current;
        return new ConfigView
        {
            Accounts = [.. current.Accounts.Select(a => new AccountView
            {
                Id = a.Id,
                Name = a.Name,
                ProviderId = a.ProviderId,
                Settings = a.Settings,
                SavedSecrets = [.. a.ProtectedSecrets.Keys],
            })],
            Records = current.Records,
            Settings = current.Settings,
        };
    }

    private Guid SaveAccount(AccountView view)
    {
        var account = BuildAccount(view);
        if (config.Current.Accounts.Any(a => a.Id != account.Id && a.Name.Equals(account.Name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new IpcException($"There is already an account named {account.Name}.");
        }

        var isNew = view.Id == Guid.Empty;
        config.Update(c => c with
        {
            Accounts = isNew ? [.. c.Accounts, account] : [.. c.Accounts.Select(a => a.Id == account.Id ? account : a)],
        });

        engine.Reset(config.Current.Records.Where(r => r.AccountId == account.Id).Select(r => r.Id));
        engine.Log(ActivityLevel.Info, isNew ? $"Added the account {account.Name}." : $"Changed the account {account.Name}.");

        // An update that was already running with the old credentials may still record a failure; this clears it.
        scheduler.Trigger(new CycleRequest(CheckAll: true));
        return account.Id;
    }

    private void DeleteAccount(Guid id)
    {
        var account = FindAccount(id);
        if (config.Current.Records.Any(r => r.AccountId == id))
        {
            throw new IpcException($"{account.Name} is still used by one or more records. Delete those first.");
        }

        config.Update(c => c with { Accounts = [.. c.Accounts.Where(a => a.Id != id)] });
        engine.Log(ActivityLevel.Info, $"Deleted the account {account.Name}.");
    }

    private async Task<IReadOnlyList<RemoteRecord>> ListRecordsAsync(AccountView view, CancellationToken ct)
    {
        var account = BuildAccount(view with { Name = view.Name.Trim().Length > 0 ? view.Name : "This account" });
        var provider = providers.Find(account.ProviderId)!;
        if (!provider.Info.HasRecordApi)
        {
            throw new IpcException($"{provider.Info.Name} cannot list its records.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ListTimeout);
        try
        {
            return await provider.ListRecordsAsync(new ProviderSettings(config.Unprotect(account)), timeout.Token).ConfigureAwait(false);
        }
        catch (ProviderException e)
        {
            throw new IpcException(e.Message, e);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new IpcException($"{provider.Info.Name} took too long to respond.", e);
        }
    }

    private Guid SaveRecord(RecordConfig record)
    {
        var account = FindAccount(record.AccountId);
        var provider = providers.Find(account.ProviderId) ?? throw new IpcException("This account uses an unknown provider.");
        try
        {
            record = record with { Hostname = provider.NormalizeHostname(record.Hostname, new ProviderSettings(account.Settings)) };
        }
        catch (FormatException e)
        {
            throw new IpcException(e.Message, e);
        }

        record = record with
        {
            UpdateIPv6 = record.UpdateIPv6 && provider.Info.SupportsIPv6,
            CreateIfMissing = record.CreateIfMissing && provider.Info.HasRecordApi,
        };
        if (!record.Types().Any())
        {
            throw new IpcException("Choose IPv4, IPv6 or both.");
        }

        var others = config.Current.Records.Where(r => r.Id != record.Id).ToList();
        if (others.Any(r => r.AccountId == record.AccountId && r.Hostname == record.Hostname && r.Types().Intersect(record.Types()).Any()))
        {
            throw new IpcException($"{record.Hostname} is already in the list.");
        }

        var isNew = record.Id == Guid.Empty;
        if (isNew)
        {
            record = record with { Id = Guid.NewGuid() };
        }
        else if (others.Count == config.Current.Records.Count)
        {
            throw new IpcException("This record no longer exists.");
        }

        config.Update(c => c with { Records = isNew ? [.. c.Records, record] : [.. c.Records.Select(r => r.Id == record.Id ? record : r)] });
        engine.Reset([record.Id]);
        engine.Log(ActivityLevel.Info, isNew ? $"Added {record.Hostname}." : $"Changed {record.Hostname}.");
        scheduler.Trigger(new CycleRequest());
        return record.Id;
    }

    private void DeleteRecord(Guid id)
    {
        var record = config.Current.Records.FirstOrDefault(r => r.Id == id) ?? throw new IpcException("This record no longer exists.");
        config.Update(c => c with { Records = [.. c.Records.Where(r => r.Id != id)] });
        engine.Reset([id]);
        engine.Log(ActivityLevel.Info, $"Stopped updating {record.Hostname}.");
    }

    private void SaveSettings(AppSettings settings)
    {
        if (settings.IntervalMinutes is < AppSettings.MinIntervalMinutes or > AppSettings.MaxIntervalMinutes)
        {
            throw new IpcException($"The interval must be between {AppSettings.MinIntervalMinutes} and {AppSettings.MaxIntervalMinutes} minutes.");
        }

        config.Update(c => c with { Settings = settings });
        scheduler.Trigger(new CycleRequest());
    }

    private AccountConfig FindAccount(Guid id) =>
        config.Current.Accounts.FirstOrDefault(a => a.Id == id) ?? throw new IpcException("This account no longer exists.");

    /// <summary>Combines what the UI sent with the secrets that are already saved, and validates the result.</summary>
    private AccountConfig BuildAccount(AccountView view)
    {
        var saved = view.Id == Guid.Empty ? null : FindAccount(view.Id);
        if (saved is not null && saved.ProviderId != view.ProviderId)
        {
            throw new IpcException("The provider of an existing account cannot be changed. Add a new account instead.");
        }

        var provider = providers.Find(view.ProviderId) ?? throw new IpcException("Choose a provider.");
        if (view.Name.Trim() is not { Length: > 0 } name)
        {
            throw new IpcException("Enter a name for the account.");
        }

        var settings = new Dictionary<string, string>();
        var secrets = new Dictionary<string, string>();
        var keepSecrets = saved is not null && !EndpointChanged(provider.Info, saved.Settings, view.Settings);
        foreach (var field in provider.Info.Fields)
        {
            if (!field.Secret)
            {
                if (view.Settings.GetValueOrDefault(field.Key)?.Trim() is { Length: > 0 } value)
                {
                    settings[field.Key] = value;
                }
            }
            else if (view.NewSecrets.TryGetValue(field.Key, out var secret))
            {
                if (secret.Length > 0)
                {
                    secrets[field.Key] = config.Protect(secret);
                }
            }
            else if (saved?.ProtectedSecrets.TryGetValue(field.Key, out var existing) == true)
            {
                if (!keepSecrets)
                {
                    throw new IpcException($"The server address changed, so enter {field.Label} again.");
                }

                secrets[field.Key] = existing;
            }
        }

        var account = new AccountConfig
        {
            Id = saved?.Id ?? Guid.NewGuid(),
            Name = name,
            ProviderId = view.ProviderId,
            Settings = settings,
            ProtectedSecrets = secrets,
        };

        try
        {
            return provider.Validate(new ProviderSettings(config.Unprotect(account))) is { } problem ? throw new IpcException(problem) : account;
        }
        catch (ProviderException e)
        {
            throw new IpcException(e.Message, e);
        }
    }

    private static bool EndpointChanged(ProviderInfo info, IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after) =>
        info.Fields.Where(f => f.IsEndpoint).Any(f => Server(before.GetValueOrDefault(f.Key)) != Server(after.GetValueOrDefault(f.Key)));

    private static string? Server(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Authority) : url;

    private static T Read<T>(IpcRequest request)
    {
        try
        {
            return request.Data is { } data && data.Deserialize<T>(Json.Options) is { } value ? value : throw new IpcException("The request is incomplete.");
        }
        catch (JsonException e)
        {
            throw new IpcException("The request could not be understood.", e);
        }
    }
}
