using System.Net;
using Amazon;
using Amazon.Route53;
using Amazon.Route53.Model;
using Amazon.Runtime;
using DdnsWindows.Core.Models;

namespace DdnsWindows.Core.Providers;

/// <param name="httpClientFactory">Replaces the SDK's own HTTP client in tests.</param>
public sealed class Route53Provider(HttpClientFactory? httpClientFactory = null) : IDnsProvider
{
    private const int NewRecordTtl = 300;

    public ProviderInfo Info { get; } = new()
    {
        Id = "route53",
        Name = "AWS Route 53",
        Help = "You need the access key of an IAM user that may list and change Route 53 records. Do not use a key of the root user.",
        HelpUrl = "https://console.aws.amazon.com/iam/",
        Steps =
        [
            "Your domain needs a public hosted zone in Route 53.",
            "Open the IAM console with the link above, choose Policies, then Create policy, and switch to the JSON editor.",
            "Replace the text with this policy: {\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Action\":[\"route53:ListHostedZones\",\"route53:ListResourceRecordSets\",\"route53:ChangeResourceRecordSets\"],\"Resource\":\"*\"}]}",
            "Give the policy a name, for example DdnsWindows, and create it.",
            "Choose Users and create a user for this app, without access to the console. Attach the new policy to it.",
            "Open the user, go to the Security credentials tab, and choose Create access key.",
            "Copy the access key ID and the secret access key into the fields below. AWS shows the secret only once.",
        ],
        Fields =
        [
            new ProviderField("accessKeyId", "Access key ID"),
            new ProviderField("secretAccessKey", "Secret access key") { Secret = true },
        ],
        HasRecordApi = true,
        RecheckInterval = TimeSpan.FromHours(1),
    };

    public Task<UpdateResult> UpdateAsync(ProviderSettings settings, RecordTarget target, CancellationToken ct) =>
        CallAsync(settings, async client =>
        {
            var zones = await GetZonesAsync(client, ct).ConfigureAwait(false);
            var zone = Hostnames.FindZone(target.Hostname, zones, ZoneName)
                ?? throw new ProviderException($"This AWS account has no public hosted zone for {target.Hostname}.", RetryPolicy.Later);

            var type = RRType.FindValue(target.Type.ToString());
            var page = await client.ListResourceRecordSetsAsync(new ListResourceRecordSetsRequest
            {
                HostedZoneId = zone.Id,
                StartRecordName = target.Hostname,
                StartRecordType = type,
                MaxItems = "10",
            }, ct).ConfigureAwait(false);

            // The listing starts at the requested name but carries on into later ones.
            var existing = (page.ResourceRecordSets ?? []).Where(r => r.Type == type && RecordName(r) == target.Hostname).ToList();
            if (existing.Any(r => r.AliasTarget is not null || !string.IsNullOrEmpty(r.SetIdentifier)))
            {
                throw new ProviderException(
                    $"{target.Hostname} is an alias or uses a routing policy, which this app does not change.", RetryPolicy.Later);
            }

            var current = existing.FirstOrDefault();
            if (current is null)
            {
                RecordRules.RequireCreateAllowed(target);
            }
            else if (current.ResourceRecords is not { Count: 1 })
            {
                throw RecordRules.MultipleRecords(target);
            }
            else if (RecordRules.IsSameAddress(current.ResourceRecords[0].Value, target.Address))
            {
                return UpdateResult.AlreadyCurrent;
            }

            await client.ChangeResourceRecordSetsAsync(new ChangeResourceRecordSetsRequest
            {
                HostedZoneId = zone.Id,
                ChangeBatch = new ChangeBatch
                {
                    Changes =
                    [
                        new Change(ChangeAction.UPSERT, new ResourceRecordSet
                        {
                            Name = target.Hostname,
                            Type = type,
                            TTL = current?.TTL ?? NewRecordTtl,
                            HealthCheckId = current?.HealthCheckId,
                            ResourceRecords = [new ResourceRecord(target.Address.ToString())],
                        }),
                    ],
                },
            }, ct).ConfigureAwait(false);
            return current is null ? UpdateResult.Created : UpdateResult.Updated;
        }, ct);

    public Task<IReadOnlyList<RemoteRecord>> ListRecordsAsync(ProviderSettings settings, CancellationToken ct) =>
        CallAsync<IReadOnlyList<RemoteRecord>>(settings, async client =>
        {
            var found = new List<RemoteRecord>();
            foreach (var zone in await GetZonesAsync(client, ct).ConfigureAwait(false))
            {
                var request = new ListResourceRecordSetsRequest { HostedZoneId = zone.Id };
                while (true)
                {
                    var page = await client.ListResourceRecordSetsAsync(request, ct).ConfigureAwait(false);
                    foreach (var set in page.ResourceRecordSets ?? [])
                    {
                        if (Enum.TryParse<RecordType>(set.Type.Value, out var type))
                        {
                            found.AddRange((set.ResourceRecords ?? []).Select(r => new RemoteRecord(RecordName(set), type, r.Value)));
                        }
                    }

                    if (page.IsTruncated != true)
                    {
                        break;
                    }

                    request.StartRecordName = page.NextRecordName;
                    request.StartRecordType = page.NextRecordType;
                    request.StartRecordIdentifier = page.NextRecordIdentifier;
                }
            }

            return found;
        }, ct);

    private static async Task<List<HostedZone>> GetZonesAsync(IAmazonRoute53 client, CancellationToken ct)
    {
        var zones = new List<HostedZone>();
        var request = new ListHostedZonesRequest();
        while (true)
        {
            var page = await client.ListHostedZonesAsync(request, ct).ConfigureAwait(false);
            zones.AddRange((page.HostedZones ?? []).Where(z => z.Config?.PrivateZone != true));
            if (page.IsTruncated != true)
            {
                return zones;
            }

            request.Marker = page.NextMarker;
        }
    }

    private static string ZoneName(HostedZone zone) => zone.Name.TrimEnd('.');

    /// <summary>Route 53 returns names with a trailing dot, and writes the wildcard as an octal escape.</summary>
    private static string RecordName(ResourceRecordSet set) => set.Name.TrimEnd('.').Replace("\\052", "*", StringComparison.Ordinal);

    private async Task<T> CallAsync<T>(ProviderSettings settings, Func<IAmazonRoute53, Task<T>> action, CancellationToken ct)
    {
        var config = new AmazonRoute53Config
        {
            RegionEndpoint = RegionEndpoint.USEast1,
            Timeout = TimeSpan.FromSeconds(30),
            MaxErrorRetry = 2,
        };
        if (httpClientFactory is not null)
        {
            config.HttpClientFactory = httpClientFactory;
        }

        using var client = new AmazonRoute53Client(new BasicAWSCredentials(settings["accessKeyId"], settings["secretAccessKey"]), config);
        try
        {
            return await action(client).ConfigureAwait(false);
        }
        catch (AmazonServiceException e)
        {
            var temporary = (int)e.StatusCode >= 500 || e.StatusCode == HttpStatusCode.TooManyRequests
                || e.StatusCode == 0 || e.ErrorCode is "Throttling" or "PriorRequestNotComplete";
            throw new ProviderException($"AWS refused the request: {e.Message}", temporary ? RetryPolicy.Soon : RetryPolicy.Later, inner: e);
        }
        catch (Exception e) when (e is AmazonClientException or HttpRequestException
            || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new ProviderException("Could not reach AWS Route 53.", RetryPolicy.Soon, inner: e);
        }
    }
}
