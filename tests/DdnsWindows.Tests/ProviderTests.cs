using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Amazon.Runtime;
using DdnsWindows.Core.Models;
using DdnsWindows.Core.Providers;
using RetryPolicy = DdnsWindows.Core.Providers.RetryPolicy;

namespace DdnsWindows.Tests;

public class ProviderTests
{
    private static readonly RecordTarget V4 = new("home.example.com", RecordType.A, IPAddress.Parse("8.8.4.4"), CreateIfMissing: false);
    private static readonly RecordTarget V6 = new("home.example.com", RecordType.AAAA, IPAddress.Parse("2a00:1450::1"), CreateIfMissing: false);

    private static ProviderSettings Settings(params (string Key, string Value)[] values) => new(values.ToDictionary(v => v.Key, v => v.Value));

    private static Task<ProviderException> Fails(Func<Task> action) => Assert.ThrowsAsync<ProviderException>(action);

    // Cloudflare

    private const string CloudflareZones =
        """{"success":true,"errors":[],"result":[{"id":"z1","name":"example.com"},{"id":"z2","name":"other.com"}],"result_info":{"page":1,"total_pages":1}}""";

    private static FakeHttp Cloudflare(string records) => new(r => FakeHttp.Reply(
        r.RequestUri!.AbsolutePath.EndsWith("/zones", StringComparison.Ordinal) ? CloudflareZones
        : r.Method == HttpMethod.Get ? $$"""{"success":true,"errors":[],"result":{{records}}}"""
        : """{"success":true,"errors":[],"result":{"id":"r1","name":"home.example.com","content":"8.8.4.4","ttl":1,"proxied":false}}"""));

    [Fact]
    public async Task Cloudflare_update_keeps_the_settings_the_user_chose()
    {
        var http = Cloudflare("""[{"id":"r1","name":"home.example.com","content":"8.8.8.8","ttl":120,"proxied":true,"comment":"front door","tags":["a:b"]}]""");
        Assert.Equal(UpdateResult.Updated, await new CloudflareProvider(http.Client).UpdateAsync(Settings(("token", " tok ")), V4, default));

        Assert.Contains("/zones/z1/dns_records?type=A&name=home.example.com", http.Requests[1].Url);
        Assert.Equal(("PATCH", "https://api.cloudflare.com/client/v4/zones/z1/dns_records/r1", "Bearer tok"), (http.Last.Method, http.Last.Url, http.Last.Authorization));
        var body = JsonNode.Parse(http.Last.Body!)!;
        Assert.Equal("8.8.4.4", (string?)body["content"]);
        Assert.Equal(120, (int?)body["ttl"]);
        Assert.True((bool?)body["proxied"]);
        Assert.Equal("front door", (string?)body["comment"]);
        Assert.Equal("a:b", (string?)body["tags"]![0]);
    }

    [Fact]
    public async Task Cloudflare_does_not_write_when_the_address_is_the_same_in_another_notation()
    {
        var http = Cloudflare("""[{"id":"r1","name":"home.example.com","content":"2a00:1450:0:0:0:0:0:1","ttl":1,"proxied":false}]""");
        Assert.Equal(UpdateResult.AlreadyCurrent, await new CloudflareProvider(http.Client).UpdateAsync(Settings(("token", "t")), V6, default));
        Assert.All(http.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public async Task Cloudflare_creates_a_missing_record_only_when_allowed()
    {
        var http = Cloudflare("[]");
        var provider = new CloudflareProvider(http.Client);
        Assert.Contains("no A record", (await Fails(() => provider.UpdateAsync(Settings(("token", "t")), V4, default))).Message);
        Assert.DoesNotContain(http.Requests, r => r.Method == "POST");

        Assert.Equal(UpdateResult.Created, await provider.UpdateAsync(Settings(("token", "t")), V4 with { CreateIfMissing = true }, default));
        Assert.Equal("POST", http.Last.Method);
    }

    [Fact]
    public async Task Cloudflare_refuses_to_choose_between_several_records()
    {
        var http = Cloudflare("""[{"id":"1","name":"h","content":"1.1.1.1","ttl":1,"proxied":false},{"id":"2","name":"h","content":"1.0.0.1","ttl":1,"proxied":false}]""");
        Assert.Contains("more than one", (await Fails(() => new CloudflareProvider(http.Client).UpdateAsync(Settings(("token", "t")), V4, default))).Message);
    }

    [Fact]
    public async Task Cloudflare_reports_the_reason_for_a_rejected_token()
    {
        var http = FakeHttp.Returning("""{"success":false,"errors":[{"code":1000,"message":"Invalid API Token"}],"result":null}""", HttpStatusCode.Forbidden);
        var error = await Fails(() => new CloudflareProvider(http.Client).UpdateAsync(Settings(("token", "t")), V4, default));
        Assert.Contains("Invalid API Token", error.Message);
        Assert.Equal(RetryPolicy.Later, error.Retry);
    }

    [Fact]
    public async Task Cloudflare_explains_a_mistyped_token()
    {
        var http = FakeHttp.Returning("""{"success":false,"errors":[{"code":6003,"message":"Invalid request headers"}],"result":null}""", HttpStatusCode.BadRequest);
        var error = await Fails(() => new CloudflareProvider(http.Client).ListRecordsAsync(Settings(("token", "t")), default));
        Assert.Contains("not a valid Cloudflare API token", error.Message);
    }

    [Fact]
    public async Task Cloudflare_reads_every_page_of_zones()
    {
        var http = new FakeHttp(r => FakeHttp.Reply(
            !r.RequestUri!.AbsolutePath.EndsWith("/zones", StringComparison.Ordinal) ? """{"success":true,"result":[{"id":"r","name":"home.example.com","content":"8.8.4.4","ttl":1,"proxied":false}]}"""
            : r.RequestUri.Query.EndsWith("page=1", StringComparison.Ordinal) ? """{"success":true,"result":[{"id":"z0","name":"other.com"}],"result_info":{"total_pages":2}}"""
            : """{"success":true,"result":[{"id":"z1","name":"example.com"}],"result_info":{"total_pages":2}}"""));
        Assert.Equal(UpdateResult.AlreadyCurrent, await new CloudflareProvider(http.Client).UpdateAsync(Settings(("token", "t")), V4, default));
    }

    // DigitalOcean

    [Fact]
    public async Task DigitalOcean_updates_the_record_in_place()
    {
        var http = new FakeHttp(r => FakeHttp.Reply(
            r.RequestUri!.AbsolutePath == "/v2/domains" ? """{"domains":[{"name":"example.com","ttl":1800}],"meta":{"total":1}}"""
            : r.Method == HttpMethod.Get ? """{"domain_records":[{"id":42,"type":"A","name":"home","data":"8.8.8.8","ttl":60}]}"""
            : """{"domain_record":{"id":42}}"""));
        Assert.Equal(UpdateResult.Updated, await new DigitalOceanProvider(http.Client).UpdateAsync(Settings(("token", "t")), V4, default));
        Assert.Equal(("PATCH", "https://api.digitalocean.com/v2/domains/example.com/records/42"), (http.Last.Method, http.Last.Url));
        Assert.Equal("""{"type":"A","data":"8.8.4.4"}""", http.Last.Body);
    }

    // GoDaddy

    private static FakeHttp GoDaddy(string records) => new(r => FakeHttp.Reply(
        r.RequestUri!.AbsolutePath == "/v1/domains" ? """[{"domain":"example.com","status":"ACTIVE"}]""" : r.Method == HttpMethod.Get ? records : ""));

    [Fact]
    public async Task GoDaddy_replaces_a_single_record_and_keeps_its_ttl()
    {
        var http = GoDaddy("""[{"data":"8.8.8.8","name":"home","ttl":3600,"type":"A"}]""");
        Assert.Equal(UpdateResult.Updated, await new GoDaddyProvider(http.Client).UpdateAsync(Settings(("key", "k"), ("secret", "s")), V4, default));
        Assert.Equal(("PUT", "https://api.godaddy.com/v1/domains/example.com/records/A/home", "sso-key k:s"), (http.Last.Method, http.Last.Url, http.Last.Authorization));
        Assert.Equal("""[{"data":"8.8.4.4","ttl":3600}]""", http.Last.Body);
    }

    [Fact]
    public async Task GoDaddy_never_overwrites_several_records()
    {
        var http = GoDaddy("""[{"data":"1.1.1.1","ttl":600},{"data":"1.0.0.1","ttl":600}]""");
        await Fails(() => new GoDaddyProvider(http.Client).UpdateAsync(Settings(("key", "k"), ("secret", "s")), V4 with { CreateIfMissing = true }, default));
        Assert.DoesNotContain(http.Requests, r => r.Method == "PUT");
    }

    [Fact]
    public async Task GoDaddy_uses_an_access_token_when_there_is_no_secret()
    {
        var http = GoDaddy("""[{"data":"8.8.4.4","ttl":600}]""");
        await new GoDaddyProvider(http.Client).UpdateAsync(Settings(("key", "pat")), V4, default);
        Assert.Equal("Bearer pat", http.Last.Authorization);
    }

    // Route 53

    private sealed class FakeAwsClientFactory(FakeHttp http) : Amazon.Runtime.HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => http.Client;

        public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;
    }

    private static FakeHttp Route53(string recordSets) => new(r => new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(
            r.Method == HttpMethod.Post
                ? """<?xml version="1.0"?><ChangeResourceRecordSetsResponse xmlns="https://route53.amazonaws.com/doc/2013-04-01/"><ChangeInfo><Id>/change/C1</Id><Status>PENDING</Status><SubmittedAt>2026-01-01T00:00:00Z</SubmittedAt></ChangeInfo></ChangeResourceRecordSetsResponse>"""
            : r.RequestUri!.AbsolutePath.EndsWith("/hostedzone", StringComparison.Ordinal)
                ? """
                  <?xml version="1.0"?><ListHostedZonesResponse xmlns="https://route53.amazonaws.com/doc/2013-04-01/"><HostedZones>
                  <HostedZone><Id>/hostedzone/ZPRIVATE</Id><Name>home.example.com.</Name><CallerReference>a</CallerReference><Config><PrivateZone>true</PrivateZone></Config></HostedZone>
                  <HostedZone><Id>/hostedzone/ZPUBLIC</Id><Name>example.com.</Name><CallerReference>b</CallerReference><Config><PrivateZone>false</PrivateZone></Config></HostedZone>
                  </HostedZones><IsTruncated>false</IsTruncated><MaxItems>100</MaxItems></ListHostedZonesResponse>
                  """
                : $"""<?xml version="1.0"?><ListResourceRecordSetsResponse xmlns="https://route53.amazonaws.com/doc/2013-04-01/"><ResourceRecordSets>{recordSets}</ResourceRecordSets><IsTruncated>false</IsTruncated><MaxItems>10</MaxItems></ListResourceRecordSetsResponse>""",
            Encoding.UTF8, "text/xml"),
    });

    private static Task<UpdateResult> UpdateRoute53(FakeHttp http, RecordTarget target) =>
        new Route53Provider(new FakeAwsClientFactory(http)).UpdateAsync(Settings(("accessKeyId", "AK"), ("secretAccessKey", "SK")), target, default);

    [Fact]
    public async Task Route53_upserts_in_the_public_zone_and_keeps_the_ttl()
    {
        var http = Route53("<ResourceRecordSet><Name>home.example.com.</Name><Type>A</Type><TTL>77</TTL><ResourceRecords><ResourceRecord><Value>8.8.8.8</Value></ResourceRecord></ResourceRecords></ResourceRecordSet>");
        Assert.Equal(UpdateResult.Updated, await UpdateRoute53(http, V4));
        Assert.Contains("/hostedzone/ZPUBLIC/rrset", http.Last.Url);
        Assert.Contains("<Action>UPSERT</Action>", http.Last.Body);
        Assert.Contains("<TTL>77</TTL>", http.Last.Body);
        Assert.Contains("<Value>8.8.4.4</Value>", http.Last.Body);
    }

    [Fact]
    public async Task Route53_ignores_the_later_names_in_the_listing()
    {
        var http = Route53("<ResourceRecordSet><Name>zebra.example.com.</Name><Type>A</Type><TTL>1</TTL><ResourceRecords><ResourceRecord><Value>8.8.4.4</Value></ResourceRecord></ResourceRecords></ResourceRecordSet>");
        Assert.Contains("no A record", (await Fails(() => UpdateRoute53(http, V4))).Message);
    }

    [Fact]
    public async Task Route53_does_not_overwrite_an_alias()
    {
        var http = Route53("<ResourceRecordSet><Name>home.example.com.</Name><Type>A</Type><AliasTarget><HostedZoneId>Z</HostedZoneId><DNSName>lb.amazonaws.com.</DNSName><EvaluateTargetHealth>false</EvaluateTargetHealth></AliasTarget></ResourceRecordSet>");
        Assert.Contains("alias", (await Fails(() => UpdateRoute53(http, V4))).Message);
        Assert.DoesNotContain(http.Requests, r => r.Method == "POST");
    }

    // Namecheap

    [Theory]
    [InlineData("home.example.com", "host=home&")]
    [InlineData("example.com", "host=%40&")]
    [InlineData("*.example.com", "host=%2A&")]
    public async Task Namecheap_sends_the_host_relative_to_the_domain(string hostname, string expected)
    {
        var http = FakeHttp.Returning("""<?xml version="1.0" encoding="utf-16"?><interface-response><IP>8.8.4.4</IP><ErrCount>0</ErrCount><Done>true</Done></interface-response>""");
        var settings = Settings(("domain", "example.com"), ("password", "p&w"));
        Assert.Equal(UpdateResult.Updated, await new NamecheapProvider(http.Client).UpdateAsync(settings, V4 with { Hostname = hostname }, default));
        Assert.Contains(expected, http.Last.Url);
        Assert.Contains("password=p%26w&ip=8.8.4.4", http.Last.Url);
    }

    [Fact]
    public async Task Namecheap_finds_errors_inside_a_successful_response()
    {
        var http = FakeHttp.Returning("<interface-response><ErrCount>1</ErrCount><errors><Err1>Passwords do not match</Err1></errors></interface-response>");
        var error = await Fails(() => new NamecheapProvider(http.Client).UpdateAsync(Settings(("domain", "example.com"), ("password", "p")), V4, default));
        Assert.Contains("Passwords do not match", error.Message);
    }

    // DuckDNS

    [Theory]
    [InlineData("OK\n8.8.4.4\n\nUPDATED", UpdateResult.Updated)]
    [InlineData("OK\n8.8.4.4\n\nNOCHANGE", UpdateResult.AlreadyCurrent)]
    public async Task DuckDns_reads_the_verbose_reply(string reply, UpdateResult expected)
    {
        var http = FakeHttp.Returning(reply);
        Assert.Equal(expected, await new DuckDnsProvider(http.Client).UpdateAsync(Settings(("token", "t")), V4 with { Hostname = "me.duckdns.org" }, default));
        Assert.Equal("https://www.duckdns.org/update?domains=me&token=t&ip=8.8.4.4&verbose=true", http.Last.Url);
    }

    [Fact]
    public async Task DuckDns_reports_a_refusal()
    {
        await Fails(() => new DuckDnsProvider(FakeHttp.Returning("KO").Client).UpdateAsync(Settings(("token", "t")), V4 with { Hostname = "me.duckdns.org" }, default));
    }

    [Theory]
    [InlineData("MyHome", "myhome.duckdns.org")]
    [InlineData("myhome.duckdns.org", "myhome.duckdns.org")]
    [InlineData("www.myhome.duckdns.org", null)]
    [InlineData("example.com", null)]
    public void DuckDns_accepts_short_and_full_names(string input, string? expected)
    {
        var provider = new DuckDnsProvider(new HttpClient());
        if (expected is null)
        {
            Assert.Throws<FormatException>(() => provider.NormalizeHostname(input, Settings()));
        }
        else
        {
            Assert.Equal(expected, provider.NormalizeHostname(input, Settings()));
        }
    }

    // DynDNS2

    private static readonly ProviderSettings Login = Settings(("username", "u"), ("password", "p"), ("server", "https://dns.test/nic/update"), ("ipv6Parameter", "myipv6"));

    [Fact]
    public async Task DynDns2_services_get_the_right_parameters()
    {
        var http = FakeHttp.Returning("good 8.8.4.4");
        await new NoIpProvider(http.Client).UpdateAsync(Login, V6, default);
        Assert.Equal("https://dynupdate.no-ip.com/nic/update?hostname=home.example.com&myip=2a00%3A1450%3A%3A1", http.Last.Url);
        Assert.Equal("Basic dTpw", http.Last.Authorization);

        await new DynuProvider(http.Client).UpdateAsync(Login, V4, default);
        Assert.Equal("https://api.dynu.com/nic/update?hostname=home.example.com&myip=8.8.4.4&myipv6=no", http.Last.Url);
        await new DynuProvider(http.Client).UpdateAsync(Login, V6, default);
        Assert.EndsWith("&myip=no&myipv6=2a00%3A1450%3A%3A1", http.Last.Url);

        await new GenericDynDns2Provider(http.Client).UpdateAsync(Login, V6, default);
        Assert.Equal("https://dns.test/nic/update?hostname=home.example.com&myipv6=2a00%3A1450%3A%3A1", http.Last.Url);
    }

    [Theory]
    [InlineData("nochg 8.8.4.4", HttpStatusCode.OK, null)]
    [InlineData("badauth", HttpStatusCode.OK, RetryPolicy.AfterUserAction)]
    [InlineData("", HttpStatusCode.Unauthorized, RetryPolicy.AfterUserAction)]
    [InlineData("nohost", HttpStatusCode.OK, RetryPolicy.AfterUserAction)]
    [InlineData("abuse", HttpStatusCode.OK, RetryPolicy.AfterUserAction)]
    [InlineData("!donator", HttpStatusCode.OK, RetryPolicy.AfterUserAction)]
    [InlineData("<html>hello</html>", HttpStatusCode.OK, RetryPolicy.AfterUserAction)]
    [InlineData("911", HttpStatusCode.OK, RetryPolicy.Soon)]
    [InlineData("oops", HttpStatusCode.InternalServerError, RetryPolicy.Soon)]
    public async Task DynDns2_replies_decide_whether_to_retry(string reply, HttpStatusCode status, RetryPolicy? expected)
    {
        var provider = new NoIpProvider(FakeHttp.Returning(reply, status).Client);
        if (expected is null)
        {
            Assert.Equal(UpdateResult.AlreadyCurrent, await provider.UpdateAsync(Login, V4, default));
            return;
        }

        var error = await Fails(() => provider.UpdateAsync(Login, V4, default));
        Assert.Equal(expected, error.Retry);
        Assert.Equal(expected == RetryPolicy.Soon ? TimeSpan.FromMinutes(30) : null, error.RetryAfter);
    }

    // Custom URL

    [Fact]
    public async Task Custom_url_fills_in_and_escapes_placeholders()
    {
        var http = FakeHttp.Returning("Updated!");
        var settings = Settings(("url", "https://dns.test/u?h={hostname}&ip={ip}&t={type}&k={password}"), ("username", "u"), ("password", "a&b"), ("successText", "updated"));
        await new CustomUrlProvider(http.Client).UpdateAsync(settings, V4, default);
        Assert.Equal("https://dns.test/u?h=home.example.com&ip=8.8.4.4&t=A&k=a%26b", http.Last.Url);
        Assert.Null(http.Last.Authorization);
    }

    [Fact]
    public async Task Custom_url_fails_without_the_success_text()
    {
        var settings = Settings(("url", "https://dns.test/u"), ("username", "u"), ("password", "p"), ("successText", "done"));
        var http = FakeHttp.Returning("error");
        await Fails(() => new CustomUrlProvider(http.Client).UpdateAsync(settings, V4, default));
        Assert.Equal("Basic dTpw", http.Last.Authorization);
    }

    [Theory]
    [InlineData("https://dns.test/u?ip={ip}", true)]
    [InlineData("http://192.168.1.1:8080/u", true)]
    [InlineData("https://{hostname}/u", false)]
    [InlineData("ftp://dns.test/", false)]
    [InlineData("dns.test/u", false)]
    public void Custom_url_must_name_a_fixed_web_server(string url, bool valid) =>
        Assert.Equal(valid, ((IDnsProvider)new CustomUrlProvider(new HttpClient())).Validate(Settings(("url", url))) is null);

    // Shared behaviour

    [Fact]
    public async Task Rate_limits_and_network_failures_are_retried_without_leaking_the_url()
    {
        var limited = new FakeHttp(_ =>
        {
            var reply = FakeHttp.Reply("", HttpStatusCode.TooManyRequests);
            reply.Headers.RetryAfter = new(TimeSpan.FromSeconds(90));
            return reply;
        });
        var settings = Settings(("token", "SECRET"));
        var error = await Fails(() => new DuckDnsProvider(limited.Client).UpdateAsync(settings, V4 with { Hostname = "me.duckdns.org" }, default));
        Assert.Equal((RetryPolicy.Soon, TimeSpan.FromSeconds(90)), (error.Retry, error.RetryAfter!.Value));

        var broken = new FakeHttp(_ => throw new HttpRequestException(HttpRequestError.NameResolutionError));
        error = await Fails(() => new DuckDnsProvider(broken.Client).UpdateAsync(settings, V4 with { Hostname = "me.duckdns.org" }, default));
        Assert.Equal(RetryPolicy.Soon, error.Retry);
        Assert.DoesNotContain("SECRET", error.Message);
    }

    [Fact]
    public void Every_provider_has_a_unique_id()
    {
        var ids = ProviderRegistry.CreateDefault(new HttpClient()).All.Select(p => p.Id).ToList();
        Assert.Equal(10, ids.Count);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void Every_provider_has_a_step_by_step_guide()
    {
        Assert.All(ProviderRegistry.CreateDefault(new HttpClient()).All, p =>
        {
            Assert.True(p.Steps.Count >= 4, p.Name);
            Assert.All(p.Steps, s => Assert.EndsWith(s.Contains("Version", StringComparison.Ordinal) ? "}" : ".", s));
            Assert.Equal("https", new Uri(p.HelpUrl).Scheme);
        });
    }

    [Theory]
    [InlineData(" Home.Example.COM. ", "home.example.com")]
    [InlineData("*.example.com", "*.example.com")]
    [InlineData("bücher.example", "xn--bcher-kva.example")]
    [InlineData("_acme.example.com", "_acme.example.com")]
    [InlineData("https://example.com", null)]
    [InlineData("localhost", null)]
    [InlineData("a..example.com", null)]
    [InlineData("-a.example.com", null)]
    [InlineData("a b.example.com", null)]
    public void Hostnames_are_cleaned_up(string input, string? expected)
    {
        if (expected is null)
        {
            Assert.Throws<FormatException>(() => Hostnames.Normalize(input));
        }
        else
        {
            Assert.Equal(expected, Hostnames.Normalize(input));
        }
    }

    [Fact]
    public void The_most_specific_zone_wins()
    {
        string[] zones = ["example.com", "dev.example.com", "ample.com"];
        Assert.Equal("dev.example.com", Hostnames.FindZone("a.dev.example.com", zones, z => z));
        Assert.Equal("example.com", Hostnames.FindZone("example.com", zones, z => z));
        Assert.Null(Hostnames.FindZone("notexample.org", zones, z => z));
    }
}
