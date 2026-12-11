using System.Net;
using System.Net.Http.Headers;
using SvaraSaar.Core;

namespace SvaraSaar.Integrations;

/// <summary>
/// Asks GitHub for SvaraSaar's latest release. The request names only the app and its version (GitHub requires a
/// User-Agent); no account, token, settings or meeting data is sent.
/// </summary>
public static class ReleaseFeed
{
    /// <summary>A newer release, or null when this copy is up to date. Throws <see cref="HttpRequestException"/> when GitHub can't be reached.</summary>
    public static async Task<AvailableUpdate?> CheckAsync(HttpClient http, Version current, string? skipped, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(current);
        using var request = new HttpRequestMessage(HttpMethod.Get, Updates.LatestReleaseApi);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("SvaraSaar", Updates.Format(current)));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;    // no release published yet
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
        }

        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return Updates.Newer(json, current, skipped);
    }
}
