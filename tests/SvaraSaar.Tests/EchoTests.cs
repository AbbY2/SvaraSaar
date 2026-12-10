using SvaraSaar.Audio;

namespace SvaraSaar.Tests;

public class EchoTests
{
    private const int Rate = 16000;

    /// <summary>Speech-like test signal: noise shaped by a slow on/off envelope (syllables).</summary>
    private static float[] Voice(int seconds, int seed, double rate = 4)
    {
        var rng = new Random(seed);
        var x = new float[seconds * Rate];
        double lp = 0;
        for (var i = 0; i < x.Length; i++)
        {
            lp = (0.7 * lp) + (0.3 * ((rng.NextDouble() * 2) - 1));                       // softer, speech-band noise
            var envelope = 0.5 + (0.5 * Math.Sin(2 * Math.PI * rate * i / Rate));
            x[i] = (float)(0.3 * lp * envelope);
        }

        return x;
    }

    private static double Db(ReadOnlySpan<float> x)
    {
        double sum = 0;
        foreach (var s in x)
        {
            sum += s * s;
        }

        return 10 * Math.Log10((sum / Math.Max(1, x.Length)) + 1e-12);
    }

    private static float[] Run(EchoCanceller aec, float[] reference, float[] mic)
    {
        var output = new List<float>();
        for (var i = 0; i + 1600 <= mic.Length; i += 1600)                                   // 100 ms chunks, like capture
        {
            aec.PushReference(reference.AsSpan(i, 1600));
            output.AddRange(aec.Process(mic.AsSpan(i, 1600)));
        }

        return [.. output];
    }

    [Fact]
    public void Removes_speaker_echo_from_the_mic()
    {
        Assert.SkipUnless(EchoCanceller.IsAvailable(), "WebRTC native library not available on this platform.");
        var call = Voice(8, 1);
        var mic = new float[call.Length];
        var delay = Rate * 40 / 1000;
        for (var i = delay; i < mic.Length; i++)
        {
            mic[i] = 0.5f * call[i - delay];                                                  // speaker bleed, 40 ms later
        }

        using var aec = new EchoCanceller();
        var cleaned = Run(aec, call, mic);
        var tail = Rate * 3;                                                                  // after the canceller has adapted
        var before = Db(mic.AsSpan(mic.Length - tail));
        var after = Db(cleaned.AsSpan(cleaned.Length - tail));
        Assert.True(before - after > 15, $"echo only reduced by {before - after:0.0} dB");
    }

    [Fact]
    public void Keeps_the_users_own_voice_when_the_call_is_silent()
    {
        Assert.SkipUnless(EchoCanceller.IsAvailable(), "WebRTC native library not available on this platform.");
        var me = Voice(6, 2, rate: 3);
        using var aec = new EchoCanceller();
        var cleaned = Run(aec, new float[me.Length], me);
        var tail = Rate * 3;
        var loss = Db(me.AsSpan(me.Length - tail)) - Db(cleaned.AsSpan(cleaned.Length - tail));
        Assert.True(loss < 6, $"own voice lost {loss:0.0} dB");
    }
}
