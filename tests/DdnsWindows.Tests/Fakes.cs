using System.Net;
using System.Text;
using DdnsWindows.Core.Models;
using DdnsWindows.Core.Network;
using DdnsWindows.Core.Providers;
using DdnsWindows.Core.Storage;

namespace DdnsWindows.Tests;

/// <summary>Answers HTTP requests from a function and remembers what was sent.</summary>
internal sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<SentRequest> Requests { get; } = [];

    public HttpClient Client => new(this);

    public SentRequest Last => Requests[^1];

    public static FakeHttp Returning(string body, HttpStatusCode status = HttpStatusCode.OK) => new(_ => Reply(body, status));

    public static HttpResponseMessage Reply(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(new SentRequest(
            request.Method.Method,
            request.RequestUri!.AbsoluteUri,
            request.Headers.Authorization?.ToString(),
            request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));
        return respond(request);
    }
}

internal sealed record SentRequest(string Method, string Url, string? Authorization, string? Body);

internal sealed class FakeProvider(bool hasRecordApi = false) : IDnsProvider
{
    public List<RecordTarget> Updates { get; } = [];

    public Func<RecordTarget, UpdateResult> OnUpdate { get; set; } = _ => UpdateResult.Updated;

    public ProviderInfo Info { get; } = new()
    {
        Id = "fake",
        Name = "Fake",
        Help = "",
        HelpUrl = "",
        Steps = [],
        Fields =
        [
            new ProviderField("server", "Server") { IsEndpoint = true },
            new ProviderField("password", "Password") { Secret = true },
        ],
        HasRecordApi = hasRecordApi,
        RecheckInterval = hasRecordApi ? TimeSpan.FromHours(1) : TimeSpan.FromDays(28),
    };

    public ProviderSettings? LastSettings { get; private set; }

    public Task<UpdateResult> UpdateAsync(ProviderSettings settings, RecordTarget target, CancellationToken ct)
    {
        LastSettings = settings;
        Updates.Add(target);
        return Task.FromResult(OnUpdate(target));
    }

    public Task<IReadOnlyList<RemoteRecord>> ListRecordsAsync(ProviderSettings settings, CancellationToken ct)
    {
        LastSettings = settings;
        return Task.FromResult<IReadOnlyList<RemoteRecord>>([new RemoteRecord("a.example.com", RecordType.A, "8.8.8.8")]);
    }
}

internal sealed class FakeDetector : IAddressDetector
{
    public string? IPv4 { get; set; } = "8.8.8.8";

    public string? IPv6 { get; set; }

    public Task<Detection> DetectAsync(RecordType type, IPAddress? lastKnown, AppSettings settings, CancellationToken ct) =>
        Task.FromResult(new Detection((type == RecordType.A ? IPv4 : IPv6) is { } a ? IPAddress.Parse(a) : null));
}

/// <summary>Reverses the text, which is enough to notice a secret that was stored or used in the wrong form.</summary>
internal sealed class FakeProtector : ISecretProtector
{
    public string Protect(string plaintext) => "enc:" + new string([.. plaintext.Reverse()]);

    public string Unprotect(string protectedText) => protectedText.StartsWith("enc:", StringComparison.Ordinal)
        ? new string([.. protectedText[4..].Reverse()])
        : throw new System.Security.Cryptography.CryptographicException("Not protected here.");
}

internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("ddnswindows-").FullName;

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
