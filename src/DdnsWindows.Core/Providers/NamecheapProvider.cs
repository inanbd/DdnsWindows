using System.Xml;
using System.Xml.Linq;

namespace DdnsWindows.Core.Providers;

public sealed class NamecheapProvider(HttpClient http) : IDnsProvider
{
    public ProviderInfo Info { get; } = new()
    {
        Id = "namecheap",
        Name = "Namecheap",
        Help = "In Domain List > Manage > Advanced DNS, turn on Dynamic DNS and copy its password. Add an \"A + Dynamic DNS\" record for each hostname. Each domain needs its own account here.",
        HelpUrl = "https://www.namecheap.com/support/knowledgebase/article.aspx/43/11/how-do-i-set-up-a-host-for-dynamic-dns/",
        Fields =
        [
            new ProviderField("domain", "Domain") { Hint = "For example example.com" },
            new ProviderField("password", "Dynamic DNS password") { Secret = true, Hint = "Not your Namecheap login password." },
        ],
        SupportsIPv6 = false,
        RecheckInterval = TimeSpan.FromDays(7),
    };

    public string NormalizeHostname(string hostname, ProviderSettings settings)
    {
        var name = Hostnames.Normalize(hostname);
        return Hostnames.IsInZone(name, settings["domain"])
            ? name
            : throw new FormatException($"This account is for {settings["domain"]}, so the hostname must end with it.");
    }

    public async Task<UpdateResult> UpdateAsync(ProviderSettings settings, RecordTarget target, CancellationToken ct)
    {
        var domain = settings["domain"];
        if (!Hostnames.IsInZone(target.Hostname, domain))
        {
            throw new ProviderException($"{target.Hostname} does not belong to {domain}.", RetryPolicy.AfterUserAction);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://dynamicdns.park-your-domain.com/update"
            + $"?host={Uri.EscapeDataString(Hostnames.RelativeName(target.Hostname, domain))}"
            + $"&domain={Uri.EscapeDataString(domain)}"
            + $"&password={Uri.EscapeDataString(settings["password"])}"
            + $"&ip={target.Address}");
        var response = await ProviderHttp.SendAsync(http, request, ct).ConfigureAwait(false);

        // Failures also arrive as HTTP 200, so the error count in the body is what matters.
        XElement? root;
        try
        {
            root = XDocument.Parse(response.Body).Root;
        }
        catch (XmlException e)
        {
            throw new ProviderException("Namecheap sent a response that could not be understood.", RetryPolicy.Soon, inner: e);
        }

        if (response.IsSuccess && root?.Element("ErrCount")?.Value.Trim() == "0")
        {
            return UpdateResult.Updated;
        }

        var error = root?.Element("errors")?.Elements().FirstOrDefault()?.Value ?? $"HTTP {(int)response.Status}";
        throw new ProviderException($"Namecheap refused the update: {error}", RetryPolicy.Later);
    }
}
