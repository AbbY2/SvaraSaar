using System.Globalization;
using System.Text.Json;

namespace SvaraSaar.Core;

/// <summary>A newer SvaraSaar on GitHub Releases. Both links point into the project's own GitHub repository.</summary>
public sealed record AvailableUpdate(Version Version, Uri PageUrl, Uri? SetupUrl, Uri? ZipUrl, DateTimeOffset? Published)
{
    public string Number => Updates.Format(Version);
}

/// <summary>
/// Reads GitHub's "latest release" answer and says whether it is newer than this copy. Only the version number and the
/// release's own download links are used; the request carries nothing about the user or their meetings.
/// </summary>
public static class Updates
{
    public const string Repository = "AbbY2/SvaraSaar";

    public static readonly Uri LatestReleaseApi = new($"https://api.github.com/repos/{Repository}/releases/latest");

    public static readonly Uri ReleasesPage = new($"https://github.com/{Repository}/releases/latest");

    private const string TrustedPrefix = $"https://github.com/{Repository}/";

    /// <summary>
    /// The update in <paramref name="releaseJson"/> when it is newer than <paramref name="current"/> and not the
    /// <paramref name="skipped"/> one; null otherwise (older, same, draft, pre-release, unreadable or not from the project).
    /// </summary>
    public static AvailableUpdate? Newer(string releaseJson, Version current, string? skipped = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(releaseJson);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }

        if (root.ValueKind != JsonValueKind.Object || Flag(root, "draft") || Flag(root, "prerelease")
            || Text(root, "tag_name") is not { } tag || ParseVersion(tag) is not { } version
            || Trusted(Text(root, "html_url")) is not { } page)
        {
            return null;
        }

        if (version <= Normalise(current) || (skipped is { Length: > 0 } && ParseVersion(skipped) == version))
        {
            return null;
        }

        Uri? setup = null, zip = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = Text(asset, "name") ?? "";
                var url = Trusted(Text(asset, "browser_download_url"));
                if (url is null)
                {
                    continue;
                }

                if (name.EndsWith("-setup-x64.exe", StringComparison.OrdinalIgnoreCase))
                {
                    setup = url;
                }
                else if (name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase))
                {
                    zip = url;
                }
            }
        }

        DateTimeOffset? published = Text(root, "published_at") is { } at
            && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var p) ? p : null;
        return new AvailableUpdate(version, page, setup, zip, published);
    }

    /// <summary>"v0.3.30" or "0.3.30" as a version; null for pre-release tags ("v0.4.0-beta") and anything else.</summary>
    public static Version? ParseVersion(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var t = text.Trim();
        if (t.StartsWith('v') || t.StartsWith('V'))
        {
            t = t[1..];
        }

        return t.Split('.').Length is >= 2 and <= 4 && t.All(c => char.IsAsciiDigit(c) || c == '.')
            && Version.TryParse(t, out var v) ? Normalise(v) : null;
    }

    /// <summary>"0.3.30" (three parts, as the releases are named).</summary>
    public static string Format(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return string.Create(CultureInfo.InvariantCulture, $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}");
    }

    /// <summary>1.2 and 1.2.0.0 compare equal to 1.2.0.</summary>
    private static Version Normalise(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    private static Uri? Trusted(string? url) =>
        url is not null && url.StartsWith(TrustedPrefix, StringComparison.Ordinal) && Uri.TryCreate(url, UriKind.Absolute, out var u) ? u : null;

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
