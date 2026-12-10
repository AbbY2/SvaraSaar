using SoundFlow.Extensions.WebRtc.Apm;

namespace SvaraSaar.Audio;

/// <summary>
/// Removes the call's voices from the microphone when they come out of laptop speakers, before speech
/// detection: WebRTC's AEC3 (the echo canceller in Chrome and many call apps) with automatic delay estimation.
/// The reference is the call app's own audio, which SvaraSaar already captures, so music or other apps do
/// not confuse it. Works on 10 ms frames of 16 kHz mono. Thread-safe: the call and mic arrive on different threads.
/// Used only when Windows' own echo canceller is not available (many laptop drivers have none).
/// </summary>
public sealed class EchoCanceller : IDisposable
{
    private const int Rate = Segmenter.SampleRate;
    private const int Frame = Rate / 100;            // 10 ms
    private const int MaxReference = Rate;           // keep at most 1 s of unplayed reference

    private readonly AudioProcessingModule _apm = new();
    private readonly StreamConfig _config = new(Rate, 1);
    private readonly Queue<float> _reference = new();
    private readonly List<float> _micPending = [];
    private readonly Lock _gate = new();
    private readonly float[][] _in = [new float[Frame]];
    private readonly float[][] _out = [new float[Frame]];

    public EchoCanceller()
    {
        using var config = new ApmConfig();
        config.SetEchoCanceller(true, false);
        var error = _apm.ApplyConfig(config);
        if (error != ApmError.NoError)
        {
            throw new InvalidOperationException($"WebRTC echo canceller could not start: {error}");
        }
    }

    /// <summary>True when the native WebRTC library can be loaded on this PC (x64 only).</summary>
    public static bool IsAvailable()
    {
        try
        {
            using var probe = new EchoCanceller();
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Audio the speakers play (the call): what to remove from the mic.</summary>
    public void PushReference(ReadOnlySpan<float> samples)
    {
        lock (_gate)
        {
            foreach (var s in samples)
            {
                _reference.Enqueue(s);
            }

            while (_reference.Count > MaxReference)
            {
                _reference.Dequeue();
            }
        }
    }

    /// <summary>Clean microphone audio. Output lags input by under 10 ms (whole frames only).</summary>
    public float[] Process(ReadOnlySpan<float> mic)
    {
        lock (_gate)
        {
            _micPending.AddRange(mic);
            var frames = _micPending.Count / Frame;
            var output = new float[frames * Frame];
            for (var f = 0; f < frames; f++)
            {
                // Reference first (what was playing), then the mic frame that may contain its echo.
                for (var i = 0; i < Frame; i++)
                {
                    _in[0][i] = _reference.Count > 0 ? _reference.Dequeue() : 0f;
                }

                _apm.ProcessReverseStream(_in, _config, _config, _out);
                _micPending.CopyTo(f * Frame, _in[0], 0, Frame);
                _apm.ProcessStream(_in, _config, _config, _out);
                Array.Copy(_out[0], 0, output, f * Frame, Frame);
            }

            _micPending.RemoveRange(0, frames * Frame);
            return output;
        }
    }

    public void Dispose()
    {
        _apm.Dispose();
        _config.Dispose();
    }
}
