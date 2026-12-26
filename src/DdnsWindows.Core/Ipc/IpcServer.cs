using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace DdnsWindows.Core.Ipc;

public enum ClientAccess
{
    /// <summary>May see the status and ask for a check.</summary>
    View,

    /// <summary>May also change the configuration.</summary>
    Manage,
}

/// <summary>Creates the pipe and identifies its clients. Both depend on Windows security, so the service supplies them.</summary>
public interface IPipeSecurity
{
    /// <param name="first">True for the first instance, which must fail if another program already owns the name.</param>
    NamedPipeServerStream Create(bool first);

    /// <summary>Called after a request has been read, because Windows only identifies a client once it has sent something.</summary>
    ClientAccess Identify(NamedPipeServerStream pipe);
}

/// <summary>Answers requests from the desktop app. Each connection carries one request and one response.</summary>
public sealed class IpcServer(IPipeSecurity security, IpcHandler handler, ILogger<IpcServer> logger)
{
    private const int MaxRequestLength = 256 * 1024;
    private static readonly TimeSpan TransferTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CreateRetryDelay = TimeSpan.FromSeconds(2);

    public async Task RunAsync(CancellationToken ct)
    {
        NamedPipeServerStream? pipe = null;
        try
        {
            while (true)
            {
                pipe ??= await OpenAsync(ct).ConfigureAwait(false);
                var connected = true;
                try
                {
                    await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // The client gave up before the connection was complete.
                    connected = false;
                }

                // Open the next instance before letting go of this one, so no other program can take the name in between.
                var current = pipe;
                pipe = TryCreate(first: false);
                if (connected)
                {
                    _ = Task.Run(() => ServeAsync(current, ct), CancellationToken.None);
                }
                else
                {
                    await current.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (pipe is not null)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task<NamedPipeServerStream> OpenAsync(CancellationToken ct)
    {
        while (true)
        {
            if (TryCreate(first: true) is { } pipe)
            {
                return pipe;
            }

            await Task.Delay(CreateRetryDelay, ct).ConfigureAwait(false);
        }
    }

    private NamedPipeServerStream? TryCreate(bool first)
    {
        try
        {
            return security.Create(first);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogError(e, "Could not open the control pipe, so the desktop app cannot connect");
            return null;
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                var request = await WithTimeout(t => IpcFrame.ReadAsync<IpcRequest>(pipe, t, MaxRequestLength), ct).ConfigureAwait(false);
                var response = await RespondAsync(request, security.Identify(pipe), ct).ConfigureAwait(false);
                await WithTimeout(async t =>
                {
                    await IpcFrame.WriteAsync(pipe, response, t).ConfigureAwait(false);

                    // Closing the pipe too early would discard a response the client has not read yet.
                    return await pipe.ReadAsync(new byte[1], t).ConfigureAwait(false);
                }, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException or OperationCanceledException)
            {
                logger.LogDebug("A client connection ended early: {Error}", e.Message);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Unexpected error while serving the desktop app");
            }
        }
    }

    private async Task<IpcResponse> RespondAsync(IpcRequest request, ClientAccess access, CancellationToken ct)
    {
        try
        {
            var result = await handler.HandleAsync(request, access, ct).ConfigureAwait(false);
            return new IpcResponse(result is null ? null : JsonSerializer.SerializeToElement(result, result.GetType(), Json.Options));
        }
        catch (IpcException e)
        {
            return new IpcResponse(Error: e.Message);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Request {Method} failed", request.Method);
            return new IpcResponse(Error: "The service ran into an unexpected error. See the Windows event log for details.");
        }
    }

    private static async Task<T> WithTimeout<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TransferTimeout);
        return await action(timeout.Token).ConfigureAwait(false);
    }
}

/// <summary>An error whose message is meant for the user.</summary>
public sealed class IpcException(string message, Exception? inner = null) : Exception(message, inner);
