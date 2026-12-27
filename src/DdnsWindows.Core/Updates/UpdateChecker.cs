using System.Net;
using System.Text.Json;

namespace DdnsWindows.Core.Updates;

/// <param name="Latest">Null if the project has not published a release yet.</param>
/// <param name="IsNewer">True if <paramref name="Latest"/> is newer than the running version.</param>
/// <param name="Url">The page to download it from.</param>
public sealed record UpdateCheck(ReleaseVersion? Latest, bool IsNewer, string Url);

public sealed class UpdateCheckException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Compares the running version with the latest release on GitHub. It never downloads or installs anything.</summary>
public sealed class UpdateChecker(HttpClient http, string currentVersion)
{
    private const string LatestRelease = "https://api.github.com/repos/inanbd/DdnsWindows/releases/latest";

    public async Task<UpdateCheck> CheckAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestRelease);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        try
        {
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheck(null, false, AppInfo.ProjectUrl + "/releases");
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                throw new UpdateCheckException("GitHub is limiting requests from your address. Try again in an hour.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new UpdateCheckException($"GitHub answered with an error (HTTP {(int)response.StatusCode}).");
            }

            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var tag = JsonSerializer.Deserialize<Release>(body, Json.Options)?.TagName;
            if (tag is null || !ReleaseVersion.TryParse(tag, out var latest))
            {
                throw new UpdateCheckException("The latest release on GitHub has no version number.");
            }

            // The link is built here, so that a reply can never send the user to another website.
            var isNewer = ReleaseVersion.TryParse(currentVersion, out var current) && latest.CompareTo(current) > 0;
            return new UpdateCheck(latest, isNewer, $"{AppInfo.ProjectUrl}/releases/tag/{Uri.EscapeDataString(tag)}");
        }
        catch (JsonException e)
        {
            throw new UpdateCheckException("GitHub sent a response that could not be understood.", e);
        }
        catch (HttpRequestException e)
        {
            throw new UpdateCheckException("GitHub could not be reached.", e);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new UpdateCheckException("GitHub did not respond in time.", e);
        }
    }

    private sealed record Release([property: System.Text.Json.Serialization.JsonPropertyName("tag_name")] string? TagName);
}
