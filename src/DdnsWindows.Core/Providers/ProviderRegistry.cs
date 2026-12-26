namespace DdnsWindows.Core.Providers;

/// <summary>All supported providers, in the order the UI lists them. To add one, implement <see cref="IDnsProvider"/> and add it here.</summary>
public sealed class ProviderRegistry(IEnumerable<IDnsProvider> providers)
{
    private readonly List<IDnsProvider> _providers = [.. providers];

    public IEnumerable<ProviderInfo> All => _providers.Select(p => p.Info);

    public IDnsProvider? Find(string id) => _providers.Find(p => p.Info.Id == id);

    public static ProviderRegistry CreateDefault(HttpClient http) => new(
    [
        new CloudflareProvider(http),
        new DuckDnsProvider(http),
        new NoIpProvider(http),
        new DynuProvider(http),
        new NamecheapProvider(http),
        new GoDaddyProvider(http),
        new Route53Provider(),
        new DigitalOceanProvider(http),
        new GenericDynDns2Provider(http),
        new CustomUrlProvider(http),
    ]);

    /// <summary>The client shared by all providers.</summary>
    public static HttpClient CreateHttpClient()
    {
        var http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = 8 * 1024 * 1024,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
        return http;
    }
}
