namespace DdnsWindows.Core.Providers;

/// <summary>Describes a provider so the UI can build its account form without provider-specific code.</summary>
public sealed record ProviderInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }

    /// <summary>One or two sentences shown above the account form: what is needed and where to find it.</summary>
    public required string Help { get; init; }
    public required string HelpUrl { get; init; }

    /// <summary>
    /// What to do on the provider's website and in the account form, one action per step. The form shows them numbered
    /// under the link to <see cref="HelpUrl"/>, and adds the closing steps that are the same for every provider.
    /// </summary>
    public required IReadOnlyList<string> Steps { get; init; }
    public required IReadOnlyList<ProviderField> Fields { get; init; }
    public string HostnameExample { get; init; } = "home.example.com";
    public bool SupportsIPv6 { get; init; } = true;

    /// <summary>
    /// True for providers whose API can read records back. These can be tested, browsed, created and re-verified.
    /// The rest only accept "set this address" requests, and some of them block clients that repeat one needlessly.
    /// </summary>
    public bool HasRecordApi { get; init; }

    /// <summary>How long a confirmed record is trusted before it is checked again, if the address has not changed.</summary>
    public required TimeSpan RecheckInterval { get; init; }
}

public sealed record ProviderField(string Key, string Label)
{
    public string? Hint { get; init; }
    public bool Required { get; init; } = true;
    public bool Secret { get; init; }
    public string Default { get; init; } = "";

    /// <summary>
    /// Marks a URL that secrets are sent to. Pointing it at a different server requires entering the secrets again,
    /// so that saved credentials cannot be redirected elsewhere.
    /// </summary>
    public bool IsEndpoint { get; init; }
}
