namespace DdnsWindows.Core.Providers;

/// <summary>Calls any URL the user provides, for services without dedicated support.</summary>
public sealed class CustomUrlProvider(HttpClient http) : IDnsProvider
{
    public ProviderInfo Info { get; } = new()
    {
        Id = "customurl",
        Name = "Custom URL",
        Help = "Calls a web address whenever your IP changes. It can contain {hostname}, {ip}, {type} (A or AAAA), {username} and {password}. Put tokens in the password field and use {password} so they are stored encrypted.",
        HelpUrl = AppInfo.ProjectUrl,
        Fields =
        [
            new ProviderField("url", "Update URL") { IsEndpoint = true, Hint = "https://example.com/update?host={hostname}&ip={ip}&key={password}" },
            new ProviderField("username", "Username") { Required = false },
            new ProviderField("password", "Password or token")
            {
                Required = false, Secret = true, Hint = "Sent as Basic authentication if a username is set and the URL does not use {password}.",
            },
            new ProviderField("successText", "Success text")
            {
                Required = false, Hint = "Treat the update as failed unless the reply contains this. Leave empty to accept any successful reply.",
            },
        ],
        RecheckInterval = TimeSpan.FromDays(28),
    };

    public string? Validate(ProviderSettings settings) =>
        ProviderSettings.FindMissingField(Info, settings) ?? ValidateUrl(settings["url"]);

    public async Task<UpdateResult> UpdateAsync(ProviderSettings settings, RecordTarget target, CancellationToken ct)
    {
        var template = settings["url"];
        var url = template
            .Replace("{hostname}", Uri.EscapeDataString(target.Hostname), StringComparison.OrdinalIgnoreCase)
            .Replace("{ip}", Uri.EscapeDataString(target.Address.ToString()), StringComparison.OrdinalIgnoreCase)
            .Replace("{type}", target.Type.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{username}", Uri.EscapeDataString(settings["username"]), StringComparison.OrdinalIgnoreCase)
            .Replace("{password}", Uri.EscapeDataString(settings["password"]), StringComparison.OrdinalIgnoreCase);

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (settings.Has("username") && !template.Contains("{password}", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.Authorization = DynDns2Provider.BasicAuth(settings["username"], settings["password"]);
        }

        var response = await ProviderHttp.SendAsync(http, request, ct).ConfigureAwait(false);
        if (!response.IsSuccess)
        {
            throw new ProviderException($"The server returned HTTP {(int)response.Status}.", RetryPolicy.Later);
        }

        if (settings.Has("successText") && !response.Body.Contains(settings["successText"], StringComparison.OrdinalIgnoreCase))
        {
            throw new ProviderException($"The reply did not contain \"{settings["successText"]}\".", RetryPolicy.Later);
        }

        return UpdateResult.Updated;
    }

    internal static string? ValidateUrl(string url) =>
        // The host must be fixed, so that a saved password always goes to the server the user chose.
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && uri.Host.Length > 0
            && !uri.Authority.Contains('{') && !uri.Authority.Contains('%')
            ? null
            : "Enter a full update URL starting with https:// or http://.";
}
