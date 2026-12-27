using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DdnsWindows.Core.Models;

namespace DdnsWindows.Core.Providers;

public sealed class CloudflareProvider(HttpClient http) : IDnsProvider
{
    private const string Api = "https://api.cloudflare.com/client/v4";
    private const int AutomaticTtl = 1;
    private const string MalformedTokenCode = "6003";

    public ProviderInfo Info { get; } = new()
    {
        Id = "cloudflare",
        Name = "Cloudflare",
        Help = "You need an API token that can edit the DNS records of your domain.",
        HelpUrl = "https://dash.cloudflare.com/profile/api-tokens",
        Steps =
        [
            "Your domain must already use Cloudflare for its DNS.",
            "Open the API tokens page with the link above, sign in, and choose Create token.",
            "Pick the \"Edit zone DNS\" template.",
            "Check the permissions. The token needs Zone > DNS > Edit and Zone > Zone > Read. Add the second one if it is not listed.",
            "Limit the token to the one domain you want to update.",
            "Continue to the summary and create the token. Copy it right away, because Cloudflare shows it only once.",
            "Paste it into API token below. The Global API Key does not work here.",
        ],
        Fields = [new ProviderField("token", "API token") { Secret = true, Hint = "An API token, not the Global API Key." }],
        HasRecordApi = true,
        RecheckInterval = TimeSpan.FromHours(1),
    };

    public async Task<UpdateResult> UpdateAsync(ProviderSettings settings, RecordTarget target, CancellationToken ct)
    {
        var zones = await GetZonesAsync(settings, ct).ConfigureAwait(false);
        var zone = Hostnames.FindZone(target.Hostname, zones, z => z.Name)
            ?? throw new ProviderException(
                $"This API token cannot see a zone for {target.Hostname}. Check that it has Zone Read and DNS Edit permission for the domain.",
                RetryPolicy.Later);

        var recordsUrl = $"{Api}/zones/{zone.Id}/dns_records";
        var query = $"?type={target.Type}&name={Uri.EscapeDataString(target.Hostname)}&per_page=100";
        var existing = (await SendAsync<List<Record>>(settings, HttpMethod.Get, recordsUrl + query, null, ct).ConfigureAwait(false)).Result ?? [];

        var address = target.Address.ToString();
        switch (existing)
        {
            case []:
                RecordRules.RequireCreateAllowed(target);
                await SendAsync<Record>(settings, HttpMethod.Post, recordsUrl, new JsonObject
                {
                    ["type"] = target.Type.ToString(),
                    ["name"] = target.Hostname,
                    ["content"] = address,
                    ["ttl"] = AutomaticTtl,
                    ["proxied"] = false,
                }, ct).ConfigureAwait(false);
                return UpdateResult.Created;

            case [var record]:
                if (RecordRules.IsSameAddress(record.Content, target.Address))
                {
                    return UpdateResult.AlreadyCurrent;
                }

                // The API documents defaults for omitted fields, so send back the ones a user may have customised.
                var body = new JsonObject
                {
                    ["type"] = target.Type.ToString(),
                    ["name"] = target.Hostname,
                    ["content"] = address,
                    ["ttl"] = record.Ttl,
                    ["proxied"] = record.Proxied,
                };
                if (!string.IsNullOrEmpty(record.Comment))
                {
                    body["comment"] = record.Comment;
                }

                if (record.Tags is { Count: > 0 } tags)
                {
                    body["tags"] = new JsonArray([.. tags.Select(t => JsonValue.Create(t))]);
                }

                await SendAsync<Record>(settings, HttpMethod.Patch, $"{recordsUrl}/{record.Id}", body, ct).ConfigureAwait(false);
                return UpdateResult.Updated;

            default:
                throw RecordRules.MultipleRecords(target);
        }
    }

    public async Task<IReadOnlyList<RemoteRecord>> ListRecordsAsync(ProviderSettings settings, CancellationToken ct)
    {
        var found = new List<RemoteRecord>();
        foreach (var zone in await GetZonesAsync(settings, ct).ConfigureAwait(false))
        {
            foreach (var type in Enum.GetValues<RecordType>())
            {
                var records = await GetPagesAsync<Record>(settings, $"{Api}/zones/{zone.Id}/dns_records?type={type}&per_page=100", ct).ConfigureAwait(false);
                found.AddRange(records.Select(r => new RemoteRecord(r.Name, type, r.Content)));
            }
        }

        return found;
    }

    private Task<List<Zone>> GetZonesAsync(ProviderSettings settings, CancellationToken ct) =>
        GetPagesAsync<Zone>(settings, $"{Api}/zones?per_page=50", ct);

    private async Task<List<T>> GetPagesAsync<T>(ProviderSettings settings, string url, CancellationToken ct)
    {
        var items = new List<T>();
        for (var page = 1; ; page++)
        {
            var response = await SendAsync<List<T>>(settings, HttpMethod.Get, $"{url}&page={page}", null, ct).ConfigureAwait(false);
            items.AddRange(response.Result ?? []);
            if (response.Result is not { Count: > 0 } || page >= (response.ResultInfo?.TotalPages ?? 1))
            {
                return items;
            }
        }
    }

    private async Task<Envelope<T>> SendAsync<T>(ProviderSettings settings, HttpMethod method, string url, JsonObject? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings["token"]);
        request.Content = body is null ? null : JsonContent.Create(body);

        var response = await ProviderHttp.SendAsync(http, request, ct).ConfigureAwait(false);
        if (response.IsSuccess && response.Read<Envelope<T>>() is { Success: true } envelope)
        {
            return envelope;
        }

        var details = response.TryReadObject()?["errors"] is JsonArray { Count: > 0 } errors ? errors[0] : null;
        if (details?["code"]?.ToString() == MalformedTokenCode)
        {
            // Cloudflare only says "Invalid request headers", which does not help anyone who mistyped a token.
            throw new ProviderException("This is not a valid Cloudflare API token. Check that you copied all of it, and that it is not the Global API Key.", RetryPolicy.Later);
        }

        var error = details?["message"]?.ToString().TrimEnd('.');
        throw new ProviderException(
            response.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? $"Cloudflare rejected the API token: {error ?? "access denied"}."
                : $"Cloudflare refused the request: {error ?? $"HTTP {(int)response.Status}"}.",
            RetryPolicy.Later);
    }

    private sealed record Envelope<T>(bool Success, T? Result, [property: System.Text.Json.Serialization.JsonPropertyName("result_info")] PageInfo? ResultInfo);

    private sealed record PageInfo([property: System.Text.Json.Serialization.JsonPropertyName("total_pages")] int? TotalPages);

    private sealed record Zone(string Id, string Name);

    private sealed record Record(string Id, string Name, string Content, int Ttl, bool Proxied, string? Comment, List<string>? Tags);
}
