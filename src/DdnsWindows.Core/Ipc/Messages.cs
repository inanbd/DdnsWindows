using System.Text.Json;
using DdnsWindows.Core.Models;

namespace DdnsWindows.Core.Ipc;

public sealed record IpcRequest(string Method, JsonElement? Data = null);

public sealed record IpcResponse(JsonElement? Data = null, string? Error = null);

public static class IpcMethods
{
    public const string GetStatus = "getStatus";
    public const string GetActivity = "getActivity";
    public const string CheckNow = "checkNow";
    public const string GetConfig = "getConfig";
    public const string UpdateRecord = "updateRecord";
    public const string SaveAccount = "saveAccount";
    public const string DeleteAccount = "deleteAccount";
    public const string ListRecords = "listRecords";
    public const string SaveRecord = "saveRecord";
    public const string DeleteRecord = "deleteRecord";
    public const string SaveSettings = "saveSettings";
}

public sealed record ConfigView
{
    public IReadOnlyList<AccountView> Accounts { get; init; } = [];
    public IReadOnlyList<RecordConfig> Records { get; init; } = [];
    public AppSettings Settings { get; init; } = new();
}

/// <summary>An account as the UI sees it. Saved secrets are never sent back; the UI only learns that they exist.</summary>
public sealed record AccountView
{
    /// <summary>Empty for an account that has not been saved yet.</summary>
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public string ProviderId { get; init; } = "";
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    /// <summary>Names of the secret fields that already have a value. Sent by the service only.</summary>
    public IReadOnlyList<string> SavedSecrets { get; init; } = [];

    /// <summary>New values for secret fields. Fields left out keep their saved value. Sent by the UI only.</summary>
    public IReadOnlyDictionary<string, string> NewSecrets { get; init; } = new Dictionary<string, string>();
}
