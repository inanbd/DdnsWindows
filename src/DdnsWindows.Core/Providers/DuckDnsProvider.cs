namespace DdnsWindows.Core.Providers;

public sealed class DuckDnsProvider(HttpClient http) : IDnsProvider
{
    private const string Suffix = ".duckdns.org";

    public ProviderInfo Info { get; } = new()
    {
        Id = "duckdns",
        Name = "DuckDNS",
        Help = "You need the token of your free DuckDNS account.",
        HelpUrl = "https://www.duckdns.org",
        Steps =
        [
            "Open duckdns.org with the link above and sign in with one of the accounts it offers.",
            "Type a name under \"domains\" and choose \"add domain\". The name myhome becomes myhome.duckdns.org.",
            "Copy the token shown at the top of the page.",
            "Paste it into Token below.",
        ],
        Fields = [new ProviderField("token", "Token") { Secret = true }],
        HostnameExample = "myhome.duckdns.org",
        RecheckInterval = TimeSpan.FromDays(1),
    };

    public string NormalizeHostname(string hostname, ProviderSettings settings)
    {
        var name = hostname.Trim().TrimEnd('.');
        name = Hostnames.Normalize(name.Contains('.') ? name : name + Suffix);
        if (!name.EndsWith(Suffix, StringComparison.Ordinal))
        {
            throw new FormatException("DuckDNS hostnames end with .duckdns.org.");
        }

        return name[..^Suffix.Length].Contains('.')
            ? throw new FormatException("Enter only your DuckDNS name. Names below it, such as www.myhome.duckdns.org, follow it automatically.")
            : name;
    }

    public async Task<UpdateResult> UpdateAsync(ProviderSettings settings, RecordTarget target, CancellationToken ct)
    {
        // "ip" accepts either address family and changes only that one.
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://www.duckdns.org/update"
            + $"?domains={Uri.EscapeDataString(target.Hostname[..^Suffix.Length])}"
            + $"&token={Uri.EscapeDataString(settings["token"])}"
            + $"&ip={Uri.EscapeDataString(target.Address.ToString())}"
            + "&verbose=true");
        var response = await ProviderHttp.SendAsync(http, request, ct).ConfigureAwait(false);

        var lines = response.Body.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (!response.IsSuccess || lines.FirstOrDefault() != "OK")
        {
            throw new ProviderException("DuckDNS refused the update. Check the token, and that the name exists in your DuckDNS account.", RetryPolicy.Later);
        }

        return lines[^1] == "NOCHANGE" ? UpdateResult.AlreadyCurrent : UpdateResult.Updated;
    }
}
