namespace SvaraSaar.Core.Models;

/// <summary>Download progress: bytes so far and total (null when the server does not say).</summary>
public readonly record struct DownloadProgress(long Bytes, long? Total);

/// <summary>
/// Finds model files in the models folder and downloads missing ones: to ".part", resumed after an
/// interruption, then renamed. When the main URL cannot be reached the model's mirrors are tried.
/// </summary>
public sealed class ModelStore(string directory, HttpClient http)
{
    public string Directory { get; } = directory;

    public string PathOf(ModelInfo model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return Path.Combine(Directory, model.FileName);
    }

    public bool IsPresent(ModelInfo model) => File.Exists(PathOf(model));

    /// <summary>Path of the model, downloading it first when it is missing.</summary>
    public async Task<string> EnsureAsync(ModelInfo model, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var path = PathOf(model);
        if (File.Exists(path))
        {
            return path;
        }

        System.IO.Directory.CreateDirectory(Directory);
        HttpRequestException? last = null;
        foreach (var url in new[] { model.Url }.Concat(model.Mirrors))
        {
            try
            {
                await DownloadAsync(url, path + ".part", progress, cancellationToken).ConfigureAwait(false);
                if (model.Sha256 is { } expected && !string.Equals(await HashAsync(path + ".part", cancellationToken).ConfigureAwait(false), expected, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(path + ".part");
                    throw new InvalidDataException($"{model.FileName} did not match its published SHA-256 and was deleted. Try again later.");
                }

                File.Move(path + ".part", path, overwrite: true);
                return path;
            }
            catch (HttpRequestException e)
            {
                last = e;   // host unreachable or refused: try the next mirror (a partial file is resumed if it is the same file)
            }
        }

        throw new HttpRequestException($"Could not download {model.FileName} from {model.Url.Host} or its mirrors.", last);
    }

    private static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private async Task DownloadAsync(Uri url, string part, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var already = File.Exists(part) ? new FileInfo(part).Length : 0;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (already > 0)
        {
            // Resume an interrupted download instead of starting again.
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(already, null);
        }

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var resumed = response.StatusCode == System.Net.HttpStatusCode.PartialContent;
        var offset = resumed ? already : 0;
        var total = response.Content.Headers.ContentLength + offset;
        var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (source.ConfigureAwait(false))
        {
            var target = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write);
            await using (target.ConfigureAwait(false))
            {
                var buffer = new byte[1 << 16];
                long done = offset;
                var lastReport = 0L;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    done += read;
                    if (done - lastReport >= 1 << 20)
                    {
                        progress?.Report(new DownloadProgress(done, total));
                        lastReport = done;
                    }
                }

                progress?.Report(new DownloadProgress(done, total));
            }
        }
    }
}
