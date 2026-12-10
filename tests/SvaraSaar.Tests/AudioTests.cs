using SvaraSaar.Audio;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.Tests;

/// <summary>Fake VAD: a frame is speech when its first sample is non-zero.</summary>
internal sealed class LoudnessVad : IVoiceActivityDetector
{
    public int FrameSamples => 512;

    public float SpeechProbability(ReadOnlySpan<float> frame) => frame[0] != 0 ? 0.9f : 0.0f;

    public void Reset()
    {
    }
}

public sealed class AudioTests : IDisposable
{
    private const int Rate = Segmenter.SampleRate;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static float[] Audio(params (double Seconds, bool Speech)[] parts) =>
        [.. parts.SelectMany(p => Enumerable.Repeat(p.Speech ? 0.3f : 0f, (int)(p.Seconds * Rate)))];

    [Fact]
    public void Segmenter_cuts_speech_on_silence_and_keeps_pre_roll()
    {
        var seg = new Segmenter(AudioSourceKind.Me, new LoudnessVad(), new CaptureSettings());
        var t0 = new DateTimeOffset(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);
        var audio = Audio((1.0, false), (2.0, true), (1.5, false), (1.0, true), (1.5, false));
        var got = seg.Feed(audio, t0.AddSeconds(audio.Length / (double)Rate));

        Assert.Equal(2, got.Count);
        Assert.InRange((got[0].Start - t0).TotalSeconds, 0.65, 1.0);   // ~300 ms pre-roll before 1.0 s
        Assert.InRange(got[0].Audio.Length / (double)Rate, 2.9, 3.4);  // pre-roll + 2 s speech + 0.9 s silence
        Assert.All(got, u => Assert.Equal(AudioSourceKind.Me, u.Source));
    }

    [Fact]
    public void Segmenter_drops_short_noise_and_cuts_long_speech()
    {
        var seg = new Segmenter(AudioSourceKind.Call, new LoudnessVad(), new CaptureSettings());
        var t0 = DateTimeOffset.UnixEpoch;
        var cough = Audio((0.3, true), (1.5, false));
        Assert.Empty(seg.Feed(cough, t0.AddSeconds(1.8)));

        var talk = Audio((60, true));
        var got = seg.Feed(talk, t0.AddSeconds(61.8)).Concat(seg.Flush()).ToList();
        Assert.Equal(3, got.Count);                                   // 28 s + 28 s + rest
        Assert.All(got, u => Assert.True(u.Audio.Length <= 28 * Rate + 512));
    }

    [Fact]
    public void Spool_round_trips_audio_and_never_lists_partial_files()
    {
        var spool = new ClipSpool(_dir);
        var start = new DateTimeOffset(2026, 11, 9, 10, 0, 0, 250, TimeSpan.Zero);
        var samples = Audio((0.5, true));
        var clip = spool.Enqueue(new Utterance(AudioSourceKind.Call, start, start.AddSeconds(0.5), samples));
        File.WriteAllText(Path.Combine(_dir, "123_456_me.part"), "half written");

        var pending = Assert.Single(spool.Pending());
        Assert.Equal(clip.Path, pending.Path);
        Assert.Equal(start, pending.Start);
        Assert.Equal(AudioSourceKind.Call, pending.Source);
        var back = ClipSpool.ReadAudio(pending);
        Assert.Equal(samples.Length, back.Length);
        Assert.Equal(0.3f, back[100], 3);

        ClipSpool.MarkFailed(pending);
        Assert.Empty(spool.Pending());
    }

    [Fact]
    public void Packer_groups_same_source_clips_that_fit_one_window()
    {
        var t = DateTimeOffset.UnixEpoch;
        QueuedClip Clip(double startS, double lengthS, AudioSourceKind s) =>
            new("x", t.AddSeconds(startS), t.AddSeconds(startS + lengthS), s);

        var pending = new[]
        {
            Clip(0, 10, AudioSourceKind.Me), Clip(12, 10, AudioSourceKind.Me), Clip(25, 10, AudioSourceKind.Me),
            Clip(40, 2, AudioSourceKind.Call),
        };
        Assert.Equal(2, ClipPacker.NextGroup(pending).Count);         // third would pass 28 s
        Assert.Single(ClipPacker.NextGroup(pending[2..]));            // next one is another source
        Assert.Empty(ClipPacker.NextGroup([]));
    }
}
