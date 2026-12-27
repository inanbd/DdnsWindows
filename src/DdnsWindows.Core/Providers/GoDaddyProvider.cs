using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DdnsWindows.Core.Models;

namespace DdnsWindows.Core.Providers;

public sealed class GoDaddyProvider(HttpClient http) : IDnsProvider
{
    private const string Api = "https://api.godaddy.com/v1/domains";
    private const int PageSize = 500;

    /// <summary>GoDaddy rejects anything lower.</summary>
    private const int MinimumTtl = 600;

    public ProviderInfo Info { get; } = new()
    {
        Id = "godaddy",
        Name = "GoDaddy",
        Help = "You need a production API key and its secret. GoDaddy does not allow API access for every account.",
        HelpUrl = "https://developer.godaddy.com/keys",
        Steps =
        [
            "Your GoDaddy account must hold at least one domain, or be on a plan that includes API access.",
            "Open the API keys page with the link above and sign in with the account that owns the domain.",
            "Create a new API key. The first one is often for the OTE test environment, which does not work here, so choose Production.",
            "Copy the key and the secret right away. The secret may not be shown again.",
            "Paste them into API key and API secret below.",
        ],
        Fields =
        [
            new ProviderField("key", "API key or access token") { Secret = true },
            new ProviderField("secret", "API secret") { Secret = true, Required = false, Hint = "Leave empty when using a personal access token." },
        ],
        HasRecordApi = true,
        RecheckInterval = TimeSpan.FromHours(1),
    };

    public async Task<UpdateResult> UpdateAsync(ProviderSettings settings, RecordTarget target, CancellationToken ct)
    {
        var domains = await GetDomainsAsync(settings, ct).ConfigureAwait(false);
        var domain = Hostnames.FindZone(target.Hostname, domains, d => d.Name)
            ?? throw new ProviderException($"This GoDaddy account has no active domain for {target.Hostname}.", RetryPolicy.Later);

        var name = Uri.EscapeDataString(Hostnames.RelativeName(target.Hostname, domain.Name));
        var url = $"{Api}/{domain.Name}/records/{target.Type}/{name}";
        var existing = (await SendAsync(settings, HttpMethod.Get, url, null, ct).ConfigureAwait(false)).Read<List<Record>>();

        if (existing.Count > 1)
        {
            // PUT replaces every record with this type and name, so it would delete the others.
            throw RecordRules.MultipleRecords(target);
        }

        if (existing is [])
        {
            RecordRules.RequireCreateAllowed(target);
        }
        else if (RecordRules.IsSameAddress(existing[0].Data, target.Address))
        {
            return UpdateResult.AlreadyCurrent;
        }

        await SendAsync(settings, HttpMethod.Put, url, new JsonArray(new JsonObject
        {
            ["data"] = target.Address.ToString(),
            ["ttl"] = Math.Max(MinimumTtl, existing.FirstOrDefault()?.Ttl ?? 0),
        }), ct).ConfigureAwait(false);
        return existing is [] ? UpdateResult.Created : UpdateResult.Updated;
    }

    public async Task<IReadOnlyList<RemoteRecord>> ListRecordsAsync(ProviderSettings settings, CancellationToken ct)
    {
        var found = new List<RemoteRecord>();
        foreach (var domain in await GetDomainsAsync(settings, ct).ConfigureAwait(false))
        {
            // One request per domain; asking per type would double the use of a small rate limit.
            var records = (await SendAsync(settings, HttpMethod.Get, $"{Api}/{domain.Name}/records", null, ct).ConfigureAwait(false)).Read<List<Record>>();
            foreach (var record in records)
            {
                if (Enum.TryParse<RecordType>(record.Type, out var type))
                {
                    found.Add(new RemoteRecord(Hostnames.FullName(record.Name ?? "@", domain.Name), type, record.Data));
                }
            }
        }

        return found;
    }

    private async Task<List<Domain>> GetDomainsAsync(ProviderSettings settings, CancellationToken ct)
    {
        var domains = new List<Domain>();
        while (true)
        {
            var marker = domains.Count == 0 ? "" : $"&marker={Uri.EscapeDataString(domains[^1].Name)}";
            var batch = (await SendAsync(settings, HttpMethod.Get, $"{Api}?statuses=ACTIVE&limit={PageSize}{marker}", null, ct).ConfigureAwait(false)).Read<List<Domain>>();
            domains.AddRange(batch);
            if (batch.Count < PageSize)
            {
                return domains;
            }
        }
    }

    private async Task<ProviderResponse> SendAsync(ProviderSettings settings, HttpMethod method, string url, JsonNode? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = settings.Has("secret")
            ? new AuthenticationHeaderValue("sso-key", $"{settings["key"]}:{settings["secret"]}")
            : new AuthenticationHeaderValue("Bearer", settings["key"]);
        request.Content = body is null ? null : JsonContent.Create(body);

        var response = await ProviderHttp.SendAsync(http, request, ct).ConfigureAwait(false);
        if (response.IsSuccess)
        {
            return response;
        }

        var message = response.TryReadObject()?["message"]?.ToString() ?? $"HTTP {(int)response.Status}";
        throw new ProviderException(
            response.Status == HttpStatusCode.Forbidden
                ? $"GoDaddy denied access: {message} GoDaddy only allows API access for some accounts."
                : $"GoDaddy refused the request: {message}",
            RetryPolicy.Later);
    }

    private sealed record Domain([property: System.Text.Json.Serialization.JsonPropertyName("domain")] string Name);

    private sealed record Record(string Data, string? Name, string? Type, int? Ttl);
}
