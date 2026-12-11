using System.Net.Http.Headers;
using System.Security.Cryptography;
using SvaraSaar.Core;

namespace SvaraSaar.Integrations;

/// <summary>
/// Downloads a release's installer for "Update now" and keeps it only if its SHA-256 matches the release's .sha256
/// file, so a broken or swapped download is never run.
/// </summary>
public static class UpdateDownloader
{
    /// <summary>
    /// The checked installer's path in <paramref name="folder"/>. Older downloads there are removed first. Throws
    /// <see cref="InvalidDataException"/> when the checksum does not match (the file is deleted) and
    /// <see cref="HttpRequestException"/> when GitHub can't be reached.
    /// </summary>
    public static async Task<string> DownloadSetupAsync(HttpClient http, AvailableUpdate update, string folder, IProgress<DownloadProgress>? progress, CancellationToken ct, TimeSpan? stallAfter = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(folder);
        if (update.SetupUrl is not { } setupUrl || update.SetupChecksumUrl is not { } sumUrl)
        {
            throw new InvalidOperationException("This release has no installer with a checksum.");
        }

        var name = Path.GetFileName(setupUrl.AbsolutePath);
        if (!name.EndsWith("-setup-x64.exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Unexpected installer name: {name}");
        }

        Directory.CreateDirectory(folder);
        foreach (var old in Directory.EnumerateFiles(folder, "SvaraSaar-*-setup-x64.exe*"))
        {
            File.Delete(old);
        }

        var expected = Updates.ParseChecksum(await GetStringAsync(http, sumUrl, ct).ConfigureAwait(false), name)
            ?? throw new InvalidDataException("The release's checksum file could not be read.");

        var target = Path.Combine(folder, name);
        var part = target + ".part";
        try
        {
            using var request = Request(setupUrl);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                long done = 0;
                var stall = stallAfter ?? TimeSpan.FromSeconds(60);
                while (true)
                {
                    int read;
                    using (var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        quiet.CancelAfter(stall);
                        try
                        {
                            read = await source.ReadAsync(buffer, quiet.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                        {
                            throw new HttpRequestException($"The download stopped: nothing arrived for {stall.TotalSeconds:0} seconds.");
                        }
                    }

                    if (read == 0)
                    {
                        break;
                    }


                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    sha.AppendData(buffer, 0, read);
                    done += read;
                    progress?.Report(new DownloadProgress(done, total));
                }

                var actual = Convert.ToHexString(sha.GetHashAndReset());
                if (!actual.Equals(expected, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("The downloaded installer does not match the release's checksum, so it was deleted.");
                }
            }

            File.Move(part, target, overwrite: true);
            progress?.Report(new DownloadProgress(new FileInfo(target).Length, new FileInfo(target).Length));
            return target;
        }
        finally
        {
            if (File.Exists(part))
            {
                File.Delete(part);
            }
        }
    }

    private static async Task<string> GetStringAsync(HttpClient http, Uri url, CancellationToken ct)
    {
        using var request = Request(url);
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private static HttpRequestMessage Request(Uri url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("SvaraSaar", "update"));
        return request;
    }
}

/// <summary>How much of the installer has arrived; <see cref="Total"/> is null when the server does not say.</summary>
public readonly record struct DownloadProgress(long Done, long? Total)
{
    public double? Fraction => Total is > 0 ? Math.Min(1.0, (double)Done / Total.Value) : null;

    /// <summary>"12 of 154 MB" or "12 MB".</summary>
    public string Text => Total is > 0 ? $"{Done / 1048576} of {Total.Value / 1048576} MB" : $"{Done / 1048576} MB";
}
