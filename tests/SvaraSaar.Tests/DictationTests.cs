using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;
using SvaraSaar.Pipeline;
using SvaraSaar.Speech;

namespace SvaraSaar.Tests;

/// <summary>Dictation mode: tidying the text, the recording buffer, and audio to text through the router.</summary>
public sealed class DictationTests
{
    /// <summary>Records the language it was asked for and answers one line per call.</summary>
    private sealed class RecordingEngine(params string[] lines) : ISpeechToTextEngine
    {
        private int _next;

        public List<string?> Languages { get; } = [];

        public string Name => "local:test";

        public bool IsCloud => false;

        public Task<TranscriptionResult> TranscribeAsync(ReadOnlyMemory<float> audio16kMono, TranscriptionOptions options, CancellationToken cancellationToken)
        {
            Languages.Add(options.Language);
            var text = lines[Math.Min(_next++, lines.Length - 1)];
            return Task.FromResult(new TranscriptionResult([new TranscribedSegment(0, audio16kMono.Length / 16000.0, text, -0.2, 0.05)], options.Language, Name));
        }
    }

    /// <summary>Speech when a frame is loud.</summary>
    private sealed class LoudnessVad : IVoiceActivityDetector
    {
        public int FrameSamples => 512;

        public float SpeechProbability(ReadOnlySpan<float> frame)
        {
            double sum = 0;
            foreach (var s in frame)
            {
                sum += s * s;
            }

            return Math.Sqrt(sum / frame.Length) > 0.05 ? 0.95f : 0.02f;
        }

        public void Reset()
        {
        }
    }

    /// <summary>Tone where <paramref name="speech"/> says, silence elsewhere (16 kHz).</summary>
    private static float[] Audio(double seconds, params (double From, double To)[] speech)
    {
        var a = new float[(int)(seconds * 16000)];
        for (var i = 0; i < a.Length; i++)
        {
            var t = i / 16000.0;
            if (speech.Any(s => t >= s.From && t < s.To))
            {
                a[i] = (float)(0.4 * Math.Sin(2 * Math.PI * 200 * t));
            }
        }

        return a;
    }

    [Theory]
    [InlineData("um so the meeting is at five", true, "So the meeting is at five")]
    [InlineData("uh, please send the report , today", true, "Please send the report, today")]
    [InlineData("hmm theek hai,, kal milte hain", true, "Theek hai, kal milte hain")]
    [InlineData("um so the meeting is at five", false, "Um so the meeting is at five")]
    [InlineData("  the album  humble umbrella ", true, "The album humble umbrella")]   // fillers only as whole words
    [InlineData("कल तक भेज दूंगा ।", true, "कल तक भेज दूंगा।")]
    [InlineData("", true, "")]
    public void Text_is_tidied(string raw, bool removeFillers, string expected) =>
        Assert.Equal(expected, DictationText.Clean(raw, removeFillers));

    [Fact]
    public void Recording_stops_growing_at_the_limit()
    {
        var session = new DictationSession(maxSeconds: 1);
        session.Add(new float[12000]);
        Assert.False(session.Full);
        Assert.Equal(0.75, session.Seconds, 2);
        session.Add(new float[12000]);
        Assert.True(session.Full);
        Assert.Equal(1, session.Seconds, 2);
    }

    [Fact]
    public async Task Speech_pieces_are_transcribed_in_order_and_joined()
    {
        var engine = new RecordingEngine("um please send the invoice", "to Meera by Friday .");
        var router = new SpeechRouter(engine, null, new SpeechSettings { Language = "hi" });
        var audio = Audio(6, (0.5, 2.0), (3.5, 5.0));            // two phrases with a pause between

        var result = await DictationSession.TranscribeAsync(audio, new LoudnessVad(), router,
            new DictationSettings { Language = "en" }, TestContext.Current.CancellationToken);

        Assert.Equal("Please send the invoice to Meera by Friday.", result.Text);
        Assert.Equal(8, result.Words);
        Assert.Equal(["en", "en"], engine.Languages);              // dictation language, not the meeting language
        Assert.Equal(6, result.AudioSeconds, 1);
        Assert.InRange(result.SpeechSeconds, 2.5, 5);
        Assert.Equal("local:test", result.Engine);
    }

    [Fact]
    public async Task Empty_language_uses_the_meeting_language_and_silence_gives_no_text()
    {
        var engine = new RecordingEngine("should not be called");
        var router = new SpeechRouter(engine, null, new SpeechSettings { Language = "hi" });

        var silent = await DictationSession.TranscribeAsync(new float[32000], new LoudnessVad(), router, new DictationSettings(), TestContext.Current.CancellationToken);
        Assert.Equal("", silent.Text);
        Assert.Empty(engine.Languages);

        await DictationSession.TranscribeAsync(Audio(3, (0.5, 2)), new LoudnessVad(), router, new DictationSettings(), TestContext.Current.CancellationToken);
        Assert.Equal(["hi"], engine.Languages);
    }

    [Fact]
    public void Dictation_settings_round_trip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            var saved = new SvaraSaarSettings { Dictation = new DictationSettings { HoldKey = "RightAlt", Toggle = "", Language = "en", RemoveFillers = false, MaxSeconds = 60 } };
            SettingsFile.Save(path, saved);
            Assert.Equal(saved.Dictation, SettingsFile.Load(path).Dictation);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
