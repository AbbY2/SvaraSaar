using System.Net;
using System.Net.Http.Headers;
using SvaraSaar.Core.Models;

namespace SvaraSaar.Tests;

/// <summary>Serves a fixed file and honours Range requests, like Hugging Face and GitHub do.</summary>
internal sealed class RangeServer(byte[] content) : HttpMessageHandler
{
    public RangeHeaderValue? LastRange { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastRange = request.Headers.Range;
        var from = (int)(request.Headers.Range?.Ranges.First().From ?? 0);
        var response = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(content[from..]),
        };
        return Task.FromResult(response);
    }
}

public sealed class ModelStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
    private static readonly ModelInfo Model = new("m", "model.bin", new Uri("https://example.test/model.bin"), 10, "MIT", "test");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public async Task Interrupted_download_resumes_from_the_part_file()
    {
        var content = Enumerable.Range(0, 200_000).Select(i => (byte)(i % 251)).ToArray();
        Directory.CreateDirectory(_dir);
        await File.WriteAllBytesAsync(Path.Combine(_dir, "model.bin.part"), content[..120_000], TestContext.Current.CancellationToken);
        var server = new RangeServer(content);
        using var http = new HttpClient(server);

        var path = await new ModelStore(_dir, http).EnsureAsync(Model, null, TestContext.Current.CancellationToken);

        Assert.Equal(120_000, server.LastRange?.Ranges.First().From);
        Assert.Equal(content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(path + ".part"));
    }

    [Fact]
    public async Task Fresh_download_writes_the_whole_file_and_present_models_are_not_fetched()
    {
        var content = new byte[5000];
        new Random(3).NextBytes(content);
        var server = new RangeServer(content);
        using var http = new HttpClient(server);
        var store = new ModelStore(_dir, http);

        var path = await store.EnsureAsync(Model, null, TestContext.Current.CancellationToken);
        Assert.Null(server.LastRange);
        Assert.Equal(content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.True(store.IsPresent(Model));
    }
}
