using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace DdnsWindows.Core.Storage;

internal static class JsonFile
{
    /// <summary>Loads a file, or returns a new object if it does not exist. An unreadable file is set aside, not overwritten.</summary>
    public static T Load<T>(string path, ILogger logger) where T : new()
    {
        if (!File.Exists(path))
        {
            return new T();
        }

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json.Options) ?? new T();
        }
        catch (JsonException e)
        {
            var backup = $"{path}.damaged-{DateTime.UtcNow:yyyyMMddHHmmss}";
            File.Move(path, backup, overwrite: true);
            logger.LogError(e, "{Path} is damaged. It was moved to {Backup} and replaced with an empty one.", path, backup);
            return new T();
        }
    }

    /// <summary>Writes to a temporary file first, so a crash or power cut cannot leave half a file behind.</summary>
    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, value, Json.Indented);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, path, overwrite: true);
    }
}
