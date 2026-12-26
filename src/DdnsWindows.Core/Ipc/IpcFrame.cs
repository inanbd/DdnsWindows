using System.Buffers.Binary;
using System.Text.Json;

namespace DdnsWindows.Core.Ipc;

/// <summary>Each message is a four-byte little-endian length followed by that many bytes of JSON.</summary>
internal static class IpcFrame
{
    private const int MaxLength = 16 * 1024 * 1024;

    public static async Task WriteAsync<T>(Stream stream, T message, CancellationToken ct)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message, Json.Options);
        var frame = new byte[json.Length + 4];
        BinaryPrimitives.WriteInt32LittleEndian(frame, json.Length);
        json.CopyTo(frame, 4);
        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken ct, int maxLength = MaxLength)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > maxLength)
        {
            throw new InvalidDataException("Invalid message length.");
        }

        var json = new byte[length];
        await stream.ReadExactlyAsync(json, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(json, Json.Options) ?? throw new InvalidDataException("Empty message.");
    }
}
