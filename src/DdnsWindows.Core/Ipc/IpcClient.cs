using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using DdnsWindows.Core.Models;
using DdnsWindows.Core.Providers;

namespace DdnsWindows.Core.Ipc;

/// <summary>Talks to the service from the desktop app or the command line.</summary>
/// <param name="verifyServer">Throws if the program at the other end of the pipe is not the service.</param>
public sealed class IpcClient(string pipeName, Action<NamedPipeClientStream>? verifyServer = null)
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Longer than the service allows itself for listing records, so its own error message arrives first.</summary>
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(75);

    public Task<StatusSnapshot> GetStatusAsync(CancellationToken ct = default) => SendAsync<StatusSnapshot>(IpcMethods.GetStatus, null, ct);

    public Task<List<ActivityEntry>> GetActivityAsync(CancellationToken ct = default) => SendAsync<List<ActivityEntry>>(IpcMethods.GetActivity, null, ct);

    public Task CheckNowAsync(CancellationToken ct = default) => SendAsync(IpcMethods.CheckNow, null, ct);

    public Task<ConfigView> GetConfigAsync(CancellationToken ct = default) => SendAsync<ConfigView>(IpcMethods.GetConfig, null, ct);

    public Task UpdateRecordAsync(Guid id, CancellationToken ct = default) => SendAsync(IpcMethods.UpdateRecord, id, ct);

    public Task<Guid> SaveAccountAsync(AccountView account, CancellationToken ct = default) => SendAsync<Guid>(IpcMethods.SaveAccount, account, ct);

    public Task DeleteAccountAsync(Guid id, CancellationToken ct = default) => SendAsync(IpcMethods.DeleteAccount, id, ct);

    /// <summary>Lists the records an account can see. It also serves to test credentials before saving them.</summary>
    public Task<List<RemoteRecord>> ListRecordsAsync(AccountView account, CancellationToken ct = default) =>
        SendAsync<List<RemoteRecord>>(IpcMethods.ListRecords, account, ct);

    public Task<Guid> SaveRecordAsync(RecordConfig record, CancellationToken ct = default) => SendAsync<Guid>(IpcMethods.SaveRecord, record, ct);

    public Task DeleteRecordAsync(Guid id, CancellationToken ct = default) => SendAsync(IpcMethods.DeleteRecord, id, ct);

    public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) => SendAsync(IpcMethods.SaveSettings, settings, ct);

    private async Task<T> SendAsync<T>(string method, object? data, CancellationToken ct) =>
        await SendAsync(method, data, ct).ConfigureAwait(false) is { } result && result.Deserialize<T>(Json.Options) is { } value
            ? value
            : throw new IpcException("The service sent an empty response.");

    private async Task<JsonElement?> SendAsync(string method, object? data, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ResponseTimeout);
        try
        {
            await using var pipe = CreatePipe();
            await pipe.ConnectAsync(ConnectTimeout, timeout.Token).ConfigureAwait(false);
            verifyServer?.Invoke(pipe);

            await IpcFrame.WriteAsync(pipe, new IpcRequest(method, data is null ? null : JsonSerializer.SerializeToElement(data, Json.Options)), timeout.Token).ConfigureAwait(false);
            var response = await IpcFrame.ReadAsync<IpcResponse>(pipe, timeout.Token).ConfigureAwait(false);
            return response.Error is null ? response.Data : throw new IpcException(response.Error);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException or InvalidDataException or JsonException
            || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new ServiceUnavailableException(e);
        }
    }

    private NamedPipeClientStream CreatePipe()
    {
        // Identification lets the service see who is calling without letting it act as them.
        const PipeOptions options = PipeOptions.Asynchronous;
        if (!OperatingSystem.IsWindows())
        {
            return new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, options);
        }

        // Asking for generic write access would include the right to create pipe instances, which only the service has.
        const PipeAccessRights rights = PipeAccessRights.ReadWrite;
        return new NamedPipeClientStream(".", pipeName, rights, options, TokenImpersonationLevel.Identification, HandleInheritability.None);
    }
}

public sealed class ServiceUnavailableException(Exception inner) : Exception("The DdnsWindows service is not responding.", inner);
