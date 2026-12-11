using System.Net;
using System.Text;
using SvaraSaar.Core;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;
using SvaraSaar.Integrations;

namespace SvaraSaar.Tests;

public sealed class UpdateTests
{
    private static readonly Version Current = new(0, 3, 29, 0);

    private static string Release(string tag = "v0.3.30", bool draft = false, bool prerelease = false,
        string page = "https://github.com/AbbY2/SvaraSaar/releases/tag/v0.3.30", string assetHost = "https://github.com/AbbY2/SvaraSaar") => $$"""
        {
          "tag_name": "{{tag}}", "draft": {{(draft ? "true" : "false")}}, "prerelease": {{(prerelease ? "true" : "false")}},
          "html_url": "{{page}}", "published_at": "2026-12-12T10:00:00Z",
          "assets": [
            { "name": "SvaraSaar-0.3.30-setup-x64.exe", "browser_download_url": "{{assetHost}}/releases/download/v0.3.30/SvaraSaar-0.3.30-setup-x64.exe" },
            { "name": "SvaraSaar-0.3.30-setup-x64.exe.sha256", "browser_download_url": "{{assetHost}}/releases/download/v0.3.30/SvaraSaar-0.3.30-setup-x64.exe.sha256" },
            { "name": "SvaraSaar-0.3.30-win-x64.zip", "browser_download_url": "{{assetHost}}/releases/download/v0.3.30/SvaraSaar-0.3.30-win-x64.zip" }
          ]
        }
        """;

    [Fact]
    public void A_newer_release_is_offered_with_its_installer_and_zip()
    {
        var update = Updates.Newer(Release(), Current);

        Assert.NotNull(update);
        Assert.Equal("0.3.30", update.Number);
        Assert.Equal("https://github.com/AbbY2/SvaraSaar/releases/tag/v0.3.30", update.PageUrl.ToString());
        Assert.EndsWith("SvaraSaar-0.3.30-setup-x64.exe", update.SetupUrl!.ToString(), StringComparison.Ordinal);
        Assert.EndsWith("SvaraSaar-0.3.30-win-x64.zip", update.ZipUrl!.ToString(), StringComparison.Ordinal);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero), update.Published);
    }

    [Theory]
    [InlineData("v0.3.29")]      // the same version
    [InlineData("v0.3.28")]      // older
    [InlineData("v0.3.30-beta")] // a pre-release tag
    [InlineData("nightly")]
    public void The_same_an_older_or_an_odd_tag_is_not_offered(string tag) =>
        Assert.Null(Updates.Newer(Release(tag), Current));

    [Fact]
    public void Drafts_and_pre_releases_are_not_offered()
    {
        Assert.Null(Updates.Newer(Release(draft: true), Current));
        Assert.Null(Updates.Newer(Release(prerelease: true), Current));
    }

    [Fact]
    public void A_skipped_version_is_not_offered_but_a_later_one_is()
    {
        Assert.Null(Updates.Newer(Release(), Current, skipped: "0.3.30"));
        Assert.NotNull(Updates.Newer(Release("v0.3.31"), Current, skipped: "0.3.30"));
    }

    [Fact]
    public void Links_outside_the_project_are_never_used()
    {
        Assert.Null(Updates.Newer(Release(page: "https://evil.example/SvaraSaar"), Current));

        var update = Updates.Newer(Release(assetHost: "https://github.com/someone-else/SvaraSaar"), Current);
        Assert.NotNull(update);         // the release page is fine, the downloads are not taken
        Assert.Null(update.SetupUrl);
        Assert.Null(update.ZipUrl);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"message":"API rate limit exceeded"}""")]
    public void Unreadable_answers_offer_nothing(string json) => Assert.Null(Updates.Newer(json, Current));

    [Theory]
    [InlineData("v0.3.30", "0.3.30")]
    [InlineData("0.4", "0.4.0")]
    [InlineData("V1.0.0", "1.0.0")]
    [InlineData("v1.0.0-rc1", null)]
    [InlineData("v1.0.0+build", null)]
    [InlineData("1", null)]
    public void Version_tags_are_read(string tag, string? expected) =>
        Assert.Equal(expected, Updates.ParseVersion(tag) is { } v ? Updates.Format(v) : null);

    [Fact]
    public async Task The_check_asks_github_for_the_latest_release_and_sends_nothing_personal()
    {
        HttpRequestMessage? seen = null;
        using var http = new HttpClient(new Reply(r => { seen = r; return (HttpStatusCode.OK, Release()); }));

        var update = await ReleaseFeed.CheckAsync(http, Current, null, CancellationToken.None);

        Assert.Equal("0.3.30", update!.Number);
        Assert.Equal("https://api.github.com/repos/AbbY2/SvaraSaar/releases/latest", seen!.RequestUri!.ToString());
        Assert.Equal(HttpMethod.Get, seen.Method);
        Assert.Equal("SvaraSaar/0.3.29", seen.Headers.UserAgent.ToString());
        Assert.Null(seen.Headers.Authorization);
        Assert.Null(seen.Content);
    }

    [Fact]
    public async Task No_release_yet_is_not_an_error_but_a_server_error_is()
    {
        using var none = new HttpClient(new Reply(_ => (HttpStatusCode.NotFound, """{"message":"Not Found"}""")));
        Assert.Null(await ReleaseFeed.CheckAsync(none, Current, null, CancellationToken.None));

        using var down = new HttpClient(new Reply(_ => (HttpStatusCode.ServiceUnavailable, "")));
        await Assert.ThrowsAsync<HttpRequestException>(() => ReleaseFeed.CheckAsync(down, Current, null, CancellationToken.None));
    }

    [Fact]
    public void The_check_is_off_until_the_user_says_yes_and_the_choice_is_saved()
    {
        var fresh = new SvaraSaarSettings();
        Assert.False(fresh.Updates.Check);
        Assert.False(fresh.Updates.Asked);

        var dir = Directory.CreateTempSubdirectory("svarasaar-updates-");
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            SettingsFile.Save(path, fresh with { Updates = new UpdateSettings { Check = true, Asked = true, Skipped = "0.3.30" } });
            var loaded = SettingsFile.Load(path).Updates;
            Assert.True(loaded.Check);
            Assert.True(loaded.Asked);
            Assert.Equal("0.3.30", loaded.Skipped);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    // ------------------------------------------------------------------ update now

    private static readonly byte[] SetupBytes = Encoding.ASCII.GetBytes(new string('S', 300_000));

    private static string Sha(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));

    private static AvailableUpdate Installable() => Updates.Newer(Release(), Current)!;

    private static HttpClient Serving(byte[] setup, string checksumFile) => new(new Reply(r =>
        r.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.Ordinal) ? (HttpStatusCode.OK, checksumFile) : (HttpStatusCode.OK, Encoding.ASCII.GetString(setup))));

    [Fact]
    public void The_installer_and_its_checksum_make_a_release_installable()
    {
        var update = Installable();
        Assert.True(update.CanInstall);
        Assert.EndsWith("SvaraSaar-0.3.30-setup-x64.exe.sha256", update.SetupChecksumUrl!.ToString(), StringComparison.Ordinal);
        Assert.False((update with { SetupChecksumUrl = null }).CanInstall);
    }

    [Theory]
    [InlineData("b5350a0fdc253030ff9b844fc8d3fdb8df13c88126c99d320fdd1926e3d4524e  SvaraSaar-0.3.30-setup-x64.exe", true)]
    [InlineData("B5350A0FDC253030FF9B844FC8D3FDB8DF13C88126C99D320FDD1926E3D4524E *SvaraSaar-0.3.30-setup-x64.exe\r\n", true)]
    [InlineData("B5350A0FDC253030FF9B844FC8D3FDB8DF13C88126C99D320FDD1926E3D4524E", true)]
    [InlineData("B5350A0FDC253030FF9B844FC8D3FDB8DF13C88126C99D320FDD1926E3D4524E  SvaraSaar-0.3.30-win-x64.zip", false)]
    [InlineData("B5350A0F  SvaraSaar-0.3.30-setup-x64.exe", false)]
    [InlineData("<html>Not found</html>", false)]
    public void Checksum_files_are_read_for_the_right_file(string text, bool read) =>
        Assert.Equal(read ? "B5350A0FDC253030FF9B844FC8D3FDB8DF13C88126C99D320FDD1926E3D4524E" : null,
            Updates.ParseChecksum(text, "SvaraSaar-0.3.30-setup-x64.exe"));

    [Fact]
    public async Task A_download_that_matches_the_checksum_is_kept_and_old_ones_are_removed()
    {
        var dir = Directory.CreateTempSubdirectory("svarasaar-update-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "SvaraSaar-0.3.29-setup-x64.exe"), "old");
            using var http = Serving(SetupBytes, $"{Sha(SetupBytes)}  SvaraSaar-0.3.30-setup-x64.exe");
            var seen = new List<DownloadProgress>();

            var path = await UpdateDownloader.DownloadSetupAsync(http, Installable(), dir.FullName, new SyncProgress(seen.Add), CancellationToken.None);

            Assert.Equal(Path.Combine(dir.FullName, "SvaraSaar-0.3.30-setup-x64.exe"), path);
            Assert.Equal(SetupBytes, File.ReadAllBytes(path));
            Assert.Equal([path], Directory.GetFiles(dir.FullName));        // the old installer and the .part are gone
            Assert.Equal(1.0, seen[^1].Fraction);
            Assert.Equal("0 of 0 MB", seen[^1].Text);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_download_that_does_not_match_the_checksum_is_deleted_and_never_returned()
    {
        var dir = Directory.CreateTempSubdirectory("svarasaar-update-");
        try
        {
            var tampered = (byte[])SetupBytes.Clone();
            tampered[^1] = (byte)'X';
            using var http = Serving(tampered, $"{Sha(SetupBytes)}  SvaraSaar-0.3.30-setup-x64.exe");

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                UpdateDownloader.DownloadSetupAsync(http, Installable(), dir.FullName, null, CancellationToken.None));
            Assert.Empty(Directory.GetFiles(dir.FullName));

            using var noSum = Serving(SetupBytes, "<html>rate limited</html>");
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                UpdateDownloader.DownloadSetupAsync(noSum, Installable(), dir.FullName, null, CancellationToken.None));
            Assert.Empty(Directory.GetFiles(dir.FullName));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_download_that_stalls_gives_up_and_leaves_nothing_behind()
    {
        var dir = Directory.CreateTempSubdirectory("svarasaar-update-");
        try
        {
            var sum = $"{Sha(SetupBytes)}  SvaraSaar-0.3.30-setup-x64.exe";
            using var http = new HttpClient(new Stalling(sum));

            var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
                UpdateDownloader.DownloadSetupAsync(http, Installable(), dir.FullName, null, CancellationToken.None, TimeSpan.FromMilliseconds(300)));

            Assert.Contains("nothing arrived", error.Message, StringComparison.Ordinal);
            Assert.Empty(Directory.GetFiles(dir.FullName));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    /// <summary>Answers the checksum, then sends the installer's headers and never a byte of it.</summary>
    private sealed class Stalling(string checksum) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(checksum) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NeverStream()) });
    }

    private sealed class NeverStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class SyncProgress(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }

    private sealed class Reply(Func<HttpRequestMessage, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, text) = answer(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") });
        }
    }
}
