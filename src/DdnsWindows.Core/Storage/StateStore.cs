using DdnsWindows.Core.Models;
using Microsoft.Extensions.Logging;

namespace DdnsWindows.Core.Storage;

/// <summary>
/// What the service has learned and done. It is kept on disk so that restarting the computer does not repeat
/// updates that providers have already accepted.
/// </summary>
public sealed class ServiceState
{
    public Dictionary<RecordType, DetectedAddress> Addresses { get; init; } = [];
    public Dictionary<string, RecordState> Records { get; init; } = [];
    public List<ActivityEntry> Activity { get; init; } = [];

    public RecordState For(Guid recordId, RecordType type)
    {
        var key = Key(recordId, type);
        if (!Records.TryGetValue(key, out var state))
        {
            Records[key] = state = new RecordState();
        }

        return state;
    }

    public static string Key(Guid recordId, RecordType type) => $"{recordId:N}:{type}";
}

public sealed class DetectedAddress
{
    public string? Address { get; set; }
    public DateTimeOffset? ChangedAt { get; set; }
    public string? Error { get; set; }
}

public sealed class RecordState
{
    /// <summary>The address the provider last confirmed.</summary>
    public string? Address { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
    public DateTimeOffset? ChangedAt { get; set; }
    public string? Error { get; set; }
    public int Failures { get; set; }
    public DateTimeOffset? RetryAt { get; set; }

    /// <summary>The provider itself asked for the wait, so even a manual update must respect it.</summary>
    public bool RetryIsMandatory { get; set; }

    /// <summary>Paused until the user changes the configuration or asks for an update.</summary>
    public bool Blocked { get; set; }
}

public sealed class StateStore
{
    private const int MaxActivity = 300;

    private readonly Lock _lock = new();
    private readonly string _path;
    private readonly ILogger _logger;
    private readonly ServiceState _state;

    public StateStore(string directory, ILogger<StateStore> logger)
    {
        _path = Path.Combine(directory, "state.json");
        _logger = logger;
        _state = JsonFile.Load<ServiceState>(_path, logger);
    }

    public T Read<T>(Func<ServiceState, T> read)
    {
        lock (_lock)
        {
            return read(_state);
        }
    }

    public void Update(Action<ServiceState> change)
    {
        lock (_lock)
        {
            change(_state);
            if (_state.Activity.Count > MaxActivity)
            {
                _state.Activity.RemoveRange(0, _state.Activity.Count - MaxActivity);
            }

            try
            {
                JsonFile.Save(_path, _state);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Keep updating DNS from memory. Losing this file only costs a few repeated updates after a restart.
                _logger.LogError(e, "Could not save {Path}", _path);
            }
        }
    }
}
