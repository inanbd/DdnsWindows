using System.Security.Cryptography;
using DdnsWindows.Core.Models;
using DdnsWindows.Core.Providers;
using Microsoft.Extensions.Logging;

namespace DdnsWindows.Core.Storage;

/// <summary>Holds the user's configuration and keeps the file on disk in step with it.</summary>
public sealed class ConfigStore
{
    private readonly Lock _lock = new();
    private readonly string _path;
    private readonly ISecretProtector _protector;
    private volatile AppConfig _current;

    public ConfigStore(string directory, ISecretProtector protector, ILogger<ConfigStore> logger)
    {
        _path = Path.Combine(directory, "config.json");
        _protector = protector;
        _current = JsonFile.Load<AppConfig>(_path, logger);
    }

    public AppConfig Current => _current;

    public void Update(Func<AppConfig, AppConfig> change)
    {
        lock (_lock)
        {
            var updated = change(_current);
            JsonFile.Save(_path, updated);
            _current = updated;
        }
    }

    public string Protect(string secret) => _protector.Protect(secret);

    /// <summary>Combines an account's settings with its decrypted secrets.</summary>
    public Dictionary<string, string> Unprotect(AccountConfig account)
    {
        var values = new Dictionary<string, string>(account.Settings);
        try
        {
            foreach (var (key, value) in account.ProtectedSecrets)
            {
                values[key] = _protector.Unprotect(value);
            }
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            throw new ProviderException(
                $"The saved credentials for {account.Name} cannot be read on this computer. Enter them again.", RetryPolicy.AfterUserAction, inner: e);
        }

        return values;
    }
}
