using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DdnsWindows.Core.Providers;

internal sealed record ProviderResponse(HttpStatusCode Status, string Body)
{
    public bool IsSuccess => (int)Status is >= 200 and <= 299;

    public T Read<T>()
    {
        try
        {
            return JsonSerializer.Deserialize<T>(Body, Json.Options) ?? throw new JsonException("Empty response.");
        }
        catch (JsonException e)
        {
            throw new ProviderException("The provider sent a response that could not be understood.", RetryPolicy.Soon, inner: e);
        }
    }

    /// <summary>Reads the body as a JSON object, or returns null if it is something else, such as an HTML error page.</summary>
    public JsonObject? TryReadObject()
    {
        try
        {
            return JsonNode.Parse(Body) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

internal static class ProviderHttp
{
    /// <summary>
    /// Sends a request and turns network failures, rate limiting and server errors into retryable
    /// <see cref="ProviderException"/>s. Error messages never contain the URL, because it can hold a password.
    /// </summary>
    /// <param name="serverErrorWait">Minimum wait after a server error, for providers that ask for one.</param>
    public static async Task<ProviderResponse> SendAsync(
        HttpClient http, HttpRequestMessage request, CancellationToken ct, TimeSpan? serverErrorWait = null)
    {
        var host = request.RequestUri?.Host;
        try
        {
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status == 429)
            {
                throw new ProviderException($"{host} is limiting requests.", RetryPolicy.Soon, RetryAfter(response) ?? TimeSpan.FromMinutes(5));
            }

            if (status >= 500)
            {
                throw new ProviderException($"{host} returned a server error (HTTP {status}).", RetryPolicy.Soon, serverErrorWait);
            }

            return new ProviderResponse(response.StatusCode, await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
        catch (HttpRequestException e)
        {
            throw new ProviderException($"Could not reach {host}: {Describe(e)}", RetryPolicy.Soon, inner: e);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new ProviderException($"{host} did not respond in time.", RetryPolicy.Soon, inner: e);
        }
    }

    private static string Describe(HttpRequestException e) => e.HttpRequestError switch
    {
        HttpRequestError.NameResolutionError => "its name could not be resolved.",
        HttpRequestError.ConnectionError => "the connection failed.",
        HttpRequestError.SecureConnectionError => "a secure connection could not be made.",
        _ => "the request failed.",
    };

    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        var wait = header?.Delta ?? (header?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
        return wait is { } w && w > TimeSpan.Zero ? w : null;
    }
}
