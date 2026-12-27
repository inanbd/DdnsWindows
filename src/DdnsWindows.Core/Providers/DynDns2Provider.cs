using System.Net;
using System.Net.Http.Headers;
using System.Text;
using DdnsWindows.Core.Models;

namespace DdnsWindows.Core.Providers;

/// <summary>
/// The "dyndns2" update protocol, which No-IP, Dynu and many smaller services share.
/// Its rules are strict: a client that repeats rejected or unnecessary updates can be blocked.
/// </summary>
public abstract class DynDns2Provider(HttpClient http) : IDnsProvider
{
    /// <summary>Dynamic DNS services treat a record as abandoned after about a month without an update.</summary>
    protected static readonly TimeSpan KeepAlive = TimeSpan.FromDays(28);

    private static readonly TimeSpan ServerErrorWait = TimeSpan.FromMinutes(30);

    protected static readonly ProviderField Username = new("username", "Username");
    protected static readonly ProviderField Password = new("password", "Password") { Secret = true };

    public abstract ProviderInfo Info { get; }

    protected abstract string BuildUrl(ProviderSettings settings, RecordTarget target);

    public virtual string? Validate(ProviderSettings settings) => ProviderSettings.FindMissingField(Info, settings);

    public async Task<UpdateResult> UpdateAsync(ProviderSettings settings, RecordTarget target, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, BuildUrl(settings, target));
        request.Headers.Authorization = BasicAuth(settings["username"], settings["password"]);
        var response = await ProviderHttp.SendAsync(http, request, ct, ServerErrorWait).ConfigureAwait(false);

        var code = response.Status == HttpStatusCode.Unauthorized
            ? "badauth"
            : response.Body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant();
        return code switch
        {
            "good" => UpdateResult.Updated,
            "nochg" => UpdateResult.AlreadyCurrent,
            "911" or "dnserr" or "servererror" => throw new ProviderException(
                $"{Info.Name} has a temporary problem ({code}).", RetryPolicy.Soon, ServerErrorWait),
            "badauth" => throw Rejected("The username or password is wrong."),
            "nohost" => throw Rejected($"{target.Hostname} does not exist in this account."),
            "notfqdn" => throw Rejected($"{target.Hostname} is not a full hostname."),
            "numhost" => throw Rejected("Too many hostnames were updated at once."),
            "abuse" => throw Rejected($"{target.Hostname} is blocked for abuse. Contact {Info.Name} support."),
            "badagent" => throw Rejected($"{Info.Name} does not accept this app."),
            "!donator" => throw Rejected("This needs a paid account."),
            _ => throw Rejected(response.IsSuccess
                ? "The server sent an unknown reply. Check that the address is a dyndns2 update URL."
                : $"The server returned HTTP {(int)response.Status}."),
        };
    }

    internal static AuthenticationHeaderValue BasicAuth(string username, string password) =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")));

    private static ProviderException Rejected(string message) => new(message, RetryPolicy.AfterUserAction);
}

public sealed class NoIpProvider(HttpClient http) : DynDns2Provider(http)
{
    public override ProviderInfo Info { get; } = new()
    {
        Id = "noip",
        Name = "No-IP",
        Help = "You need the username and password of a DDNS key. Your No-IP login may work too, but a key is safer.",
        HelpUrl = "https://my.noip.com",
        Steps =
        [
            "Open my.noip.com with the link above and sign in, or create a free account.",
            "Go to the DNS Records page. Create a hostname, or open the one you already have.",
            "Select Enable Dynamic DNS and save. A window for setting up Dynamic DNS opens.",
            "Choose Windows, enter any description, and choose Generate DDNS Key.",
            "Copy the username and password of the key right away, because No-IP shows the password only once.",
            "Enter them below. When you add the record, use your real hostname, not all.ddnskey.com.",
            "Free hostnames must be confirmed every 30 days, so watch for the email from No-IP.",
        ],
        Fields = [Username with { Label = "Username or email" }, Password with { Label = "Password" }],
        HostnameExample = "myhome.ddns.net",
        RecheckInterval = KeepAlive,
    };

    // "myip" accepts either address family.
    protected override string BuildUrl(ProviderSettings settings, RecordTarget target) =>
        "https://dynupdate.no-ip.com/nic/update"
        + $"?hostname={Uri.EscapeDataString(target.Hostname)}&myip={Uri.EscapeDataString(target.Address.ToString())}";
}

public sealed class DynuProvider(HttpClient http) : DynDns2Provider(http)
{
    public override ProviderInfo Info { get; } = new()
    {
        Id = "dynu",
        Name = "Dynu",
        Help = "You need your Dynu username and an IP update password.",
        HelpUrl = "https://www.dynu.com/ControlPanel/ManageCredentials",
        Steps =
        [
            "Sign in at dynu.com, or create a free account.",
            "In the control panel, open DDNS Services and add a hostname if you do not have one yet.",
            "Open the credentials page with the link above and set an IP update password. It can only change addresses, so it is safer than your login password.",
            "Enter your Dynu username below. It is listed in the control panel under My Account.",
            "Enter the IP update password below.",
        ],
        Fields = [Username, Password with { Label = "IP update password" }],
        HostnameExample = "myhome.dynu.net",
        RecheckInterval = KeepAlive,
    };

    // Dynu fills in a missing address family from the connection, so the other one is switched off explicitly.
    protected override string BuildUrl(ProviderSettings settings, RecordTarget target)
    {
        var address = Uri.EscapeDataString(target.Address.ToString());
        var (v4, v6) = target.Type == RecordType.A ? (address, "no") : ("no", address);
        return $"https://api.dynu.com/nic/update?hostname={Uri.EscapeDataString(target.Hostname)}&myip={v4}&myipv6={v6}";
    }
}

public sealed class GenericDynDns2Provider(HttpClient http) : DynDns2Provider(http)
{
    public override ProviderInfo Info { get; } = new()
    {
        Id = "dyndns2",
        Name = "Other DynDNS2 service",
        Help = "For any service that supports the DynDNS2 protocol. Its help pages list the update server, which usually ends in /nic/update.",
        HelpUrl = AppInfo.ProjectUrl,
        Steps =
        [
            "Create the hostname on the website of your service.",
            "Look in its help pages for \"DynDNS2\", \"dyndns2 protocol\" or \"router setup\", and note the update server.",
            "Enter the full address into Update URL below. It usually starts with https:// and ends in /nic/update.",
            "Enter your username and password. If the service offers a separate update password or key, use that one.",
            "Leave IPv6 parameter as it is, unless the help pages name another one, such as myipv6.",
        ],
        Fields =
        [
            new ProviderField("server", "Update URL") { IsEndpoint = true, Default = "https://members.dyndns.org/nic/update" },
            Username,
            Password,
            new ProviderField("ipv6Parameter", "IPv6 parameter") { Default = "myip", Hint = "Usually myip. Some services use myipv6." },
        ],
        RecheckInterval = KeepAlive,
    };

    public override string? Validate(ProviderSettings settings) =>
        base.Validate(settings) ?? CustomUrlProvider.ValidateUrl(settings["server"]);

    protected override string BuildUrl(ProviderSettings settings, RecordTarget target)
    {
        var server = settings["server"];
        var parameter = target.Type == RecordType.A ? "myip" : settings["ipv6Parameter"];
        return server + (server.Contains('?') ? '&' : '?')
            + $"hostname={Uri.EscapeDataString(target.Hostname)}"
            + $"&{Uri.EscapeDataString(parameter)}={Uri.EscapeDataString(target.Address.ToString())}";
    }
}
