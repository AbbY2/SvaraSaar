using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SvaraSaar.Audio;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;
using SvaraSaar.Speech;

namespace SvaraSaar.Pipeline;

public sealed record DictationResult(string Text, double AudioSeconds, double SpeechSeconds, string Engine)
{
    public int Words => Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
}

/// <summary>Tidies dictated text: fillers out, spacing and punctuation fixed, first letter capitalised.</summary>
public static partial class DictationText
{
    public static string Clean(string? raw, bool removeFillers)
    {
        var t = Space().Replace((raw ?? "").Trim(), " ");
        if (removeFillers)
        {
            t = Filler().Replace(t, "");
            t = Space().Replace(t, " ").Trim();
            t = LeadingPunct().Replace(t, "");
        }

        t = BeforePunct().Replace(t, "$1");                     // "word ," -> "word,"
        t = RepeatedPunct().Replace(t, "$1");                   // ",," -> ","
        if (t.Length > 0 && char.IsLower(t[0]))
        {
            t = char.ToUpper(t[0], CultureInfo.InvariantCulture) + t[1..];
        }

        return t.Trim();
    }

    // English and Hindi fillers, alone (with an optional comma), never inside a word.
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:u+m+|u+h+|e+r+m+|h+m+|a+h+|mm+|उम्म?|हम्म?)(?![\p{L}\p{N}])[,.]?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Filler();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    [GeneratedRegex(@"^[\s,.;:]+")]
    private static partial Regex LeadingPunct();

    [GeneratedRegex(@"\s+([,.;:!?।])")]
    private static partial Regex BeforePunct();

    [GeneratedRegex(@"([,;:])\1+")]
    private static partial Regex RepeatedPunct();
}

/// <summary>
/// Dictation mode: records the microphone while the key is held, then cuts the recording at pauses (the same
/// speech detection as calls), transcribes each piece with the user's speech engine and joins the text.
/// Nothing is saved: not the audio, not the text. Only the minutes count in the usage meter.
/// </summary>
public sealed class DictationSession : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly List<float> _samples = [];
    private readonly int _maxSamples;
    private IAudioCapture? _capture;

    public DictationSession(int maxSeconds)
    {
        _maxSamples = Math.Max(1, maxSeconds) * Segmenter.SampleRate;
    }

    public double Seconds
    {
        get
        {
            lock (_gate)
            {
                return _samples.Count / (double)Segmenter.SampleRate;
            }
        }
    }

    /// <summary>True when the longest allowed dictation is reached.</summary>
    public bool Full
    {
        get
        {
            lock (_gate)
            {
                return _samples.Count >= _maxSamples;
            }
        }
    }

    /// <summary>Loudness of the newest audio, 0..1, for the indicator.</summary>
    public float Level => _capture?.Level ?? 0;

    /// <summary>Open the default microphone and start collecting audio.</summary>
    public async Task StartAsync(IAudioCapture? capture, CancellationToken cancellationToken)
    {
        _capture = capture ?? new WasapiAudioCapture(AudioSourceKind.Me, CaptureTarget.Microphone());
        _capture.AudioAvailable += (_, chunk) => Add(chunk.Samples);
        await _capture.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Add(ReadOnlySpan<float> samples)
    {
        lock (_gate)
        {
            var room = _maxSamples - _samples.Count;
            if (room > 0)
            {
                _samples.AddRange(samples[..Math.Min(room, samples.Length)]);
            }
        }
    }

    /// <summary>Close the microphone and hand over what was recorded.</summary>
    public async Task<float[]> StopAsync()
    {
        if (_capture is not null)
        {
            await _capture.DisposeAsync().ConfigureAwait(false);
            _capture = null;
        }

        lock (_gate)
        {
            var audio = _samples.ToArray();
            _samples.Clear();
            return audio;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_capture is not null)
        {
            await _capture.DisposeAsync().ConfigureAwait(false);
            _capture = null;
        }
    }

    /// <summary>Recorded audio to text: speech pieces at pauses, each transcribed, joined and tidied.</summary>
    public static async Task<DictationResult> TranscribeAsync(float[] audio, IVoiceActivityDetector vad, SpeechRouter router, DictationSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(settings);
        var capture = new CaptureSettings { MinSpeechMs = 250, SilenceEndMs = 700 };
        var segmenter = new Segmenter(AudioSourceKind.Me, vad, capture);
        var end = DateTimeOffset.UtcNow;
        var pieces = segmenter.Feed(audio, end).Concat(segmenter.Flush()).ToList();
        var text = new StringBuilder();
        var engine = "";
        foreach (var piece in pieces)
        {
            var result = await router.TranscribeAsync(piece.Audio, settings.Language, cancellationToken).ConfigureAwait(false);
            engine = result.Engine;
            foreach (var s in result.Segments)
            {
                text.Append(' ').Append(s.Text.Trim());
            }
        }

        return new DictationResult(DictationText.Clean(text.ToString(), settings.RemoveFillers), audio.Length / (double)Segmenter.SampleRate,
            pieces.Sum(p => p.Audio.Length) / (double)Segmenter.SampleRate, engine);
    }
}
