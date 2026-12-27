using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DdnsWindows.Core.Models;

namespace DdnsWindows.Core.Providers;

public sealed class DigitalOceanProvider(HttpClient http) : IDnsProvider
{
    private const string Api = "https://api.digitalocean.com/v2/domains";
    private const int PageSize = 200;
    private const int NewRecordTtl = 300;

    public ProviderInfo Info { get; } = new()
    {
        Id = "digitalocean",
        Name = "DigitalOcean",
        Help = "You need a personal access token that can read and update your domains.",
        HelpUrl = "https://cloud.digitalocean.com/account/api/tokens",
        Steps =
        [
            "Your domain must already be listed in the DigitalOcean control panel.",
            "Open the tokens page with the link above, sign in, and choose Generate New Token.",
            "Enter a name and choose when the token expires. Updates stop on that day, so make a note of it.",
            "Select Custom Scopes, then domain:read and domain:update. Add domain:create if this app should create missing records.",
            "Choose Generate Token and copy it right away, because DigitalOcean shows it only once.",
            "Paste it into Access token below.",
        ],
        Fields = [new ProviderField("token", "Access token") { Secret = true }],
        HasRecordApi = true,
        RecheckInterval = TimeSpan.FromHours(1),
    };

    public async Task<UpdateResult> UpdateAsync(ProviderSettings settings, RecordTarget target, CancellationToken ct)
    {
        var domains = await GetDomainsAsync(settings, ct).ConfigureAwait(false);
        var domain = Hostnames.FindZone(target.Hostname, domains, d => d.Name)
            ?? throw new ProviderException($"This DigitalOcean account has no domain for {target.Hostname}.", RetryPolicy.Later);

        var recordsUrl = $"{Api}/{domain.Name}/records";
        var existing = (await SendAsync<RecordList>(settings, HttpMethod.Get,
            $"{recordsUrl}?type={target.Type}&name={Uri.EscapeDataString(target.Hostname)}&per_page={PageSize}", null, ct).ConfigureAwait(false)).Records;

        var body = new JsonObject { ["type"] = target.Type.ToString(), ["data"] = target.Address.ToString() };
        switch (existing)
        {
            case []:
                RecordRules.RequireCreateAllowed(target);
                body["name"] = Hostnames.RelativeName(target.Hostname, domain.Name);
                body["ttl"] = NewRecordTtl;
                await SendAsync<JsonObject>(settings, HttpMethod.Post, recordsUrl, body, ct).ConfigureAwait(false);
                return UpdateResult.Created;

            case [var record]:
                if (RecordRules.IsSameAddress(record.Data, target.Address))
                {
                    return UpdateResult.AlreadyCurrent;
                }

                await SendAsync<JsonObject>(settings, HttpMethod.Patch, $"{recordsUrl}/{record.Id}", body, ct).ConfigureAwait(false);
                return UpdateResult.Updated;

            default:
                throw RecordRules.MultipleRecords(target);
        }
    }

    public async Task<IReadOnlyList<RemoteRecord>> ListRecordsAsync(ProviderSettings settings, CancellationToken ct)
    {
        var found = new List<RemoteRecord>();
        foreach (var domain in await GetDomainsAsync(settings, ct).ConfigureAwait(false))
        {
            foreach (var type in Enum.GetValues<RecordType>())
            {
                for (var page = 1; ; page++)
                {
                    var records = (await SendAsync<RecordList>(settings, HttpMethod.Get,
                        $"{Api}/{domain.Name}/records?type={type}&per_page={PageSize}&page={page}", null, ct).ConfigureAwait(false)).Records;
                    found.AddRange(records.Select(r => new RemoteRecord(Hostnames.FullName(r.Name, domain.Name), type, r.Data)));
                    if (records.Count < PageSize)
                    {
                        break;
                    }
                }
            }
        }

        return found;
    }

    private async Task<List<Domain>> GetDomainsAsync(ProviderSettings settings, CancellationToken ct)
    {
        var domains = new List<Domain>();
        for (var page = 1; ; page++)
        {
            var batch = (await SendAsync<DomainList>(settings, HttpMethod.Get, $"{Api}?per_page={PageSize}&page={page}", null, ct).ConfigureAwait(false)).Domains;
            domains.AddRange(batch);
            if (batch.Count < PageSize)
            {
                return domains;
            }
        }
    }

    private async Task<T> SendAsync<T>(ProviderSettings settings, HttpMethod method, string url, JsonObject? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings["token"]);
        request.Content = body is null ? null : JsonContent.Create(body);

        var response = await ProviderHttp.SendAsync(http, request, ct).ConfigureAwait(false);
        if (response.IsSuccess)
        {
            return response.Read<T>();
        }

        var message = response.TryReadObject()?["message"]?.ToString() ?? $"HTTP {(int)response.Status}";
        throw new ProviderException($"DigitalOcean refused the request: {message}", RetryPolicy.Later);
    }

    private sealed record DomainList
    {
        public List<Domain> Domains { get; init; } = [];
    }

    private sealed record Domain(string Name);

    private sealed record RecordList
    {
        [JsonPropertyName("domain_records")]
        public List<Record> Records { get; init; } = [];
    }

    private sealed record Record(long Id, string Name, string Data);
}
