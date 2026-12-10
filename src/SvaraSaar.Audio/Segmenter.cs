using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.Audio;

/// <summary>A finished piece of speech, ready for speech-to-text. Audio is 16 kHz mono float.</summary>
public sealed record Utterance(AudioSourceKind Source, DateTimeOffset Start, DateTimeOffset End, float[] Audio);

/// <summary>
/// Turns a stream of 16 kHz audio into utterances using a voice activity detector. Silence is thrown
/// away here, so nothing but speech is ever written to disk. Uses on/off hysteresis, a short pre-roll
/// so the first syllable is kept, a silence timeout and a maximum length.
/// </summary>
public sealed class Segmenter
{
    public const int SampleRate = 16000;

    private readonly AudioSourceKind _source;
    private readonly IVoiceActivityDetector _vad;
    private readonly float _onThreshold;
    private readonly float _offThreshold;
    private readonly int _frame;
    private readonly int _minFrames;
    private readonly int _endFrames;
    private readonly int _maxFrames;
    private readonly int _preFrames;

    private readonly List<float> _buffer = [];
    private readonly Queue<float[]> _preRoll = new();
    private readonly List<float[]> _frames = [];
    private int _speechFrames;
    private int _silence;
    private bool _active;
    private DateTimeOffset _start;

    public Segmenter(AudioSourceKind source, IVoiceActivityDetector vad, CaptureSettings settings)
    {
        ArgumentNullException.ThrowIfNull(vad);
        ArgumentNullException.ThrowIfNull(settings);
        _source = source;
        _vad = vad;
        _frame = vad.FrameSamples;
        _onThreshold = settings.VadOnThreshold;
        _offThreshold = settings.VadOffThreshold;
        _minFrames = Math.Max(1, MsToFrames(settings.MinSpeechMs));
        _endFrames = Math.Max(1, MsToFrames(settings.SilenceEndMs));
        _maxFrames = (int)(settings.MaxClipSeconds * SampleRate / _frame);
        _preFrames = Math.Max(1, MsToFrames(settings.PreRollMs));
    }

    public bool InSpeech => _active;

    /// <summary>Feed audio that ended at <paramref name="endedAt"/>; returns any utterances it finished.</summary>
    public IReadOnlyList<Utterance> Feed(ReadOnlySpan<float> samples, DateTimeOffset endedAt)
    {
        var finished = new List<Utterance>();
        foreach (var s in samples)
        {
            _buffer.Add(s);
        }

        var count = _buffer.Count / _frame;
        if (count == 0)
        {
            return finished;
        }

        var firstFrameStart = endedAt - Seconds(_buffer.Count);
        for (var i = 0; i < count; i++)
        {
            var frame = _buffer.GetRange(i * _frame, _frame).ToArray();
            var frameEnd = firstFrameStart + Seconds((i + 1) * _frame);
            var p = _vad.SpeechProbability(frame);
            if (!_active)
            {
                _preRoll.Enqueue(frame);
                if (_preRoll.Count > _preFrames)
                {
                    _preRoll.Dequeue();
                }

                if (p >= _onThreshold)
                {
                    _active = true;
                    _frames.Clear();
                    _frames.AddRange(_preRoll);
                    _preRoll.Clear();
                    _start = frameEnd - Seconds(_frames.Count * _frame);
                    _speechFrames = 1;
                    _silence = 0;
                }
            }
            else
            {
                _frames.Add(frame);
                if (p >= _offThreshold)
                {
                    _speechFrames++;
                    _silence = 0;
                }
                else
                {
                    _silence++;
                }

                if (_silence >= _endFrames || _frames.Count >= _maxFrames)
                {
                    if (Finish() is { } u)
                    {
                        finished.Add(u);
                    }
                }
            }
        }

        _buffer.RemoveRange(0, count * _frame);
        return finished;
    }

    /// <summary>End any open utterance (on pause or stop) and reset the detector.</summary>
    public IReadOnlyList<Utterance> Flush()
    {
        var u = Finish();
        _vad.Reset();
        _buffer.Clear();
        _preRoll.Clear();
        return u is null ? [] : [u];
    }

    private Utterance? Finish()
    {
        if (!_active)
        {
            return null;
        }

        _active = false;
        var speech = _speechFrames;
        var audio = _frames.SelectMany(f => f).ToArray();
        _frames.Clear();
        _speechFrames = 0;
        _silence = 0;
        return speech < _minFrames ? null : new Utterance(_source, _start, _start + Seconds(audio.Length), audio);
    }

    private int MsToFrames(int ms) => ms * SampleRate / 1000 / _frame;

    private static TimeSpan Seconds(int samples) => TimeSpan.FromSeconds((double)samples / SampleRate);
}
