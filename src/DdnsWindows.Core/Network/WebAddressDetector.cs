using System.Net;
using System.Net.Sockets;
using DdnsWindows.Core.Models;
using Microsoft.Extensions.Logging;

namespace DdnsWindows.Core.Network;

/// <summary>Finds the public address by asking web services which address a request came from.</summary>
public sealed class WebAddressDetector(HttpClient ipv4, HttpClient ipv6, ILogger<WebAddressDetector> logger)
{
    private static readonly Uri[] IPv4Services =
    [
        new("https://1.1.1.1/cdn-cgi/trace"),
        new("https://api.ipify.org"),
        new("https://ipv4.icanhazip.com"),
        new("https://checkip.amazonaws.com"),
    ];

    private static readonly Uri[] IPv6Services =
    [
        new("https://[2606:4700:4700::1111]/cdn-cgi/trace"),
        new("https://api6.ipify.org"),
        new("https://ipv6.icanhazip.com"),
    ];

    /// <summary>
    /// Asks the services in turn. A new address is only believed once two of them agree on it, so one faulty
    /// service cannot send every record to the wrong place.
    /// </summary>
    public async Task<Detection> DetectAsync(RecordType type, IPAddress? lastKnown, CancellationToken ct)
    {
        var (http, services) = type == RecordType.A ? (ipv4, IPv4Services) : (ipv6, IPv6Services);
        var answers = new List<IPAddress>();
        foreach (var service in services)
        {
            var answer = await AskAsync(http, service, type, ct).ConfigureAwait(false);
            if (answer is null)
            {
                continue;
            }

            if (answer.Equals(lastKnown) || answers.Contains(answer))
            {
                return new Detection(answer);
            }

            answers.Add(answer);
        }

        if (answers.Count > 1)
        {
            logger.LogWarning("Services disagree about the public {Type} address: {Answers}", type, string.Join(", ", answers));
            return new Detection(null, "Different services see different addresses. Your connection may switch between several.");
        }

        // If only one service could be reached, trusting it is better than never updating.
        return new Detection(answers.SingleOrDefault());
    }

    /// <summary>Creates a client that only connects over one address family and never through a proxy.</summary>
    public static HttpClient CreateHttpClient(RecordType type)
    {
        var family = AddressRules.Family(type);
        var http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectCallback = async (context, ct) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, family, ct).ConfigureAwait(false);
                var socket = new Socket(family, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        })
        {
            Timeout = TimeSpan.FromSeconds(8),
            MaxResponseContentBufferSize = 64 * 1024,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);

        // A connection kept open across an address change would report the old address.
        http.DefaultRequestHeaders.ConnectionClose = true;
        return http;
    }

    internal static IPAddress? Parse(string body, RecordType type)
    {
        // Cloudflare's trace page has one "key=value" per line; the others return only the address.
        var line = body.Split('\n').FirstOrDefault(l => l.StartsWith("ip=", StringComparison.Ordinal));
        var text = (line is null ? body : line[3..]).Trim();
        return IPAddress.TryParse(text, out var address)
            && address.AddressFamily == AddressRules.Family(type)
            && AddressRules.IsPublic(address)
            ? address
            : null;
    }

    private async Task<IPAddress?> AskAsync(HttpClient http, Uri service, RecordType type, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync(service, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), type)
                : null;
        }
        catch (Exception e) when (e is HttpRequestException or SocketException
            || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogDebug("{Host} did not answer: {Error}", service.Host, e.Message);
            return null;
        }
    }
}
