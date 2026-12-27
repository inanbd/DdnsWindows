using System.IO.Pipes;
using System.Text;

namespace DdnsWindows.Core.Ipc;

/// <summary>
/// Brings one message back from the elevated installer. Windows does not let a program read the output of a process
/// that it started with administrator rights, so without this the app could only say that something went wrong.
/// </summary>
public sealed class InstallReport : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    private readonly NamedPipeServerStream _pipe;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task<string> _message;

    public InstallReport()
    {
        _pipe = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        _message = ReadAsync();
    }

    public string Name { get; } = $"DdnsWindows.Install.{Guid.NewGuid():N}";

    /// <summary>Call this once the installer has ended. Returns null if it left no message.</summary>
    public async Task<string?> GetMessageAsync()
    {
        try
        {
            var message = await _message.WaitAsync(Timeout).ConfigureAwait(false);
            return message.Length == 0 ? null : message;
        }
        catch (Exception e) when (e is TimeoutException or IOException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Used by the installer. A lost message must not turn a successful installation into a failed one.</summary>
    public static async Task SendAsync(string name, string message)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(Timeout, CancellationToken.None).ConfigureAwait(false);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(message)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            // The app was closed in the meantime.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _pipe.DisposeAsync().ConfigureAwait(false);
        await _message.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default).ConfigureAwait(false);
        _stop.Dispose();
    }

    private async Task<string> ReadAsync()
    {
        await _pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
        using var reader = new StreamReader(_pipe, Encoding.UTF8, leaveOpen: true);
        return await reader.ReadToEndAsync(_stop.Token).ConfigureAwait(false);
    }
}
