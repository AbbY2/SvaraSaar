using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;
using SvaraSaar.Speech;

namespace SvaraSaar.Tests;

internal sealed class FakeEngine(string name, bool cloud, Func<TranscriptionResult> answer) : ISpeechToTextEngine
{
    public int Calls { get; private set; }

    public string Name => name;

    public bool IsCloud => cloud;

    public Task<TranscriptionResult> TranscribeAsync(ReadOnlyMemory<float> audio16kMono, TranscriptionOptions options, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(answer());
    }
}

internal sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

public class SpeechTests
{
    private static TranscriptionResult Result(string engine, params TranscribedSegment[] segments) => new(segments, "hi", engine);

    private static readonly SpeechSettings CloudOn = new() { CloudEnabled = true };

    [Fact]
    public async Task Rate_limit_switches_to_local_until_retry_after()
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        var local = new FakeEngine("local", false, () => Result("local", new TranscribedSegment(0, 1, "local text", -0.2, 0.01)));
        var cloud = new FakeEngine("cloud", true, () => throw new RateLimitedException("limit", TimeSpan.FromMinutes(10)));
        var router = new SpeechRouter(local, cloud, CloudOn, clock);

        var r = await router.TranscribeAsync(new float[16000], TestContext.Current.CancellationToken);
        Assert.Equal("local", r.Engine);
        Assert.False(router.CloudReady);
        Assert.NotNull(router.LastError);

        await router.TranscribeAsync(new float[16000], TestContext.Current.CancellationToken);
        Assert.Equal(1, cloud.Calls);                                  // not retried while cooling down

        clock.Now = clock.Now.AddMinutes(11);
        Assert.True(router.CloudReady);
    }

    [Fact]
    public async Task Cloud_is_never_used_unless_enabled()
    {
        var local = new FakeEngine("local", false, () => Result("local"));
        var cloud = new FakeEngine("cloud", true, () => Result("cloud"));
        var router = new SpeechRouter(local, cloud, new SpeechSettings());

        await router.TranscribeAsync(new float[16000], TestContext.Current.CancellationToken);
        Assert.Equal(0, cloud.Calls);
        Assert.Equal(1, local.Calls);
    }

    [Fact]
    public async Task Hallucinations_and_junk_are_dropped()
    {
        var local = new FakeEngine("local", false, () => Result("local",
            new TranscribedSegment(0, 1, "kal tak deploy kar dena", -0.3, 0.05),
            new TranscribedSegment(1, 2, "Thank you for watching.", -0.4, 0.1),
            new TranscribedSegment(2, 3, "ghost words", -1.5, 0.8)));
        var router = new SpeechRouter(local, null, new SpeechSettings());

        var r = await router.TranscribeAsync(new float[48000], TestContext.Current.CancellationToken);
        Assert.Equal("kal tak deploy kar dena", Assert.Single(r.Segments).Text);
    }
}
