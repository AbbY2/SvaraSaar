using Microsoft.Data.Sqlite;
using NAudio.Wave;
using SvaraSaar.Audio;
using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Models;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;
using SvaraSaar.Pipeline;
using SvaraSaar.Speech;

namespace SvaraSaar.Tests;

public sealed class PipelineTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _db;
    private readonly ConversationStore _store;
    private readonly ClipSpool _spool;

    public PipelineTests()
    {
        Directory.CreateDirectory(_dir);
        _db = SvaraSaarDatabase.Open(Path.Combine(_dir, "p.db"), "k");
        _store = new ConversationStore(_db, new ConversationSettings());
        _spool = new ClipSpool(Path.Combine(_dir, "queue"));
    }

    public void Dispose()
    {
        _db.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);

    private QueuedClip Clip(double startS, double seconds, AudioSourceKind source) =>
        _spool.Enqueue(new Utterance(source, T0.AddSeconds(startS), T0.AddSeconds(startS + seconds),
            new float[(int)(seconds * Segmenter.SampleRate)]));

    [Fact]
    public async Task Worker_maps_packed_segments_back_to_their_clips_and_empties_the_spool()
    {
        Clip(0, 2, AudioSourceKind.Call);
        Clip(3, 2, AudioSourceKind.Call);
        // The packed window is clip 1 (0-2 s), 0.4 s gap, clip 2 (2.4-4.4 s).
        var engine = new FakeEngine("fake", false, () => new TranscriptionResult(
        [
            new TranscribedSegment(0.2, 1.8, "first clip text", -0.2, 0.01),
            new TranscribedSegment(2.6, 4.2, "second clip text", -0.2, 0.01),
        ], "en", "fake"));
        using var worker = new TranscriptionWorker(_spool, new SpeechRouter(engine, null, new SpeechSettings()), _store);

        var saved = await worker.ProcessNextGroupAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(saved);
        Assert.Equal(["first clip text", "second clip text"], saved.Select(s => s.Text));
        Assert.Equal(T0.AddSeconds(0.2), saved[0].StartedAt);
        Assert.Equal(T0.AddSeconds(3.2), saved[1].StartedAt);       // 2.6 s in the window = 0.2 s into clip 2
        Assert.Equal(1, engine.Calls);
        Assert.Empty(_spool.Pending());
        Assert.Null(await worker.ProcessNextGroupAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Mic_line_that_repeats_the_call_is_dropped_as_echo()
    {
        _store.AddSegment(new NewSegment(T0, T0.AddSeconds(3), AudioSourceKind.Call, "please deploy the fix to QA today"));
        Clip(0.3, 3, AudioSourceKind.Me);
        var engine = new FakeEngine("fake", false, () => new TranscriptionResult(
            [new TranscribedSegment(0, 2.8, "please deploy the fix to QA to day", -0.3, 0.02)], "en", "fake"));
        using var worker = new TranscriptionWorker(_spool, new SpeechRouter(engine, null, new SpeechSettings()), _store);

        var saved = await worker.ProcessNextGroupAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(saved);
        Assert.Empty(saved);
        Assert.Empty(_spool.Pending());
    }

    [Fact]
    public async Task Failing_window_is_set_aside_and_reported()
    {
        Clip(0, 1, AudioSourceKind.Me);
        var engine = new FakeEngine("fake", false, () => throw new InvalidOperationException("model crashed"));
        using var worker = new TranscriptionWorker(_spool, new SpeechRouter(engine, null, new SpeechSettings()), _store);
        TranscriptionFailure? failure = null;
        worker.Failed += (_, f) => failure = f;

        var saved = await worker.ProcessNextGroupAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(saved);
        Assert.Empty(saved);
        Assert.Equal("model crashed", failure?.Error.Message);
        Assert.Empty(_spool.Pending());
        Assert.Single(Directory.GetFiles(_spool.Directory, "*.failed"));
    }

    [Fact]
    public void Converter_turns_48k_float_stereo_into_16k_mono()
    {
        var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var converter = new PcmConverter(format);
        var produced = new List<float>();
        for (var block = 0; block < 10; block++)
        {
            var bytes = new byte[4800 * 2 * 4];                                     // 100 ms
            for (var i = 0; i < 4800; i++)
            {
                var v = 0.5f * MathF.Sin(2 * MathF.PI * 440 * ((block * 4800) + i) / 48000f);
                BitConverter.TryWriteBytes(bytes.AsSpan(i * 8), v);                 // left
                BitConverter.TryWriteBytes(bytes.AsSpan((i * 8) + 4), v);           // right
            }

            produced.AddRange(converter.Convert(bytes));
        }

        Assert.InRange(produced.Count, 15_800, 16_000);                             // ~1 s at 16 kHz
        var rms = Math.Sqrt(produced.Skip(1000).Average(x => x * x));
        Assert.InRange(rms, 0.33, 0.38);                                            // 0.5 / sqrt(2)
    }

    [Fact]
    public void Converter_handles_16bit_pcm_at_16k_without_resampling()
    {
        var converter = new PcmConverter(new WaveFormat(16000, 16, 1));
        var bytes = new byte[320];
        BitConverter.TryWriteBytes(bytes.AsSpan(0), (short)16384);
        var samples = converter.Convert(bytes);
        Assert.Equal(160, samples.Length);
        Assert.Equal(0.5f, samples[0], 3);
        Assert.All(converter.Convert(bytes, silent: true), s => Assert.Equal(0f, s));
    }

    [Fact]
    public void Silero_vad_scores_silence_and_noise_low()
    {
        var path = Path.Combine(new AppPaths().ModelsDir, ModelCatalog.SileroVad.FileName);
        Assert.SkipUnless(File.Exists(path), "Silero VAD model not downloaded (run `svarasaar models download`).");

        using var vad = new SileroVad(path);
        var silence = new float[512];
        var rng = new Random(1);
        var noise = Enumerable.Range(0, 512).Select(_ => (float)(rng.NextDouble() - 0.5) * 0.02f).ToArray();
        var onSilence = Enumerable.Range(0, 30).Select(_ => vad.SpeechProbability(silence)).ToList();
        vad.Reset();
        var onNoise = Enumerable.Range(0, 30).Select(_ => vad.SpeechProbability(noise)).ToList();
        Assert.All(onSilence, p => Assert.InRange(p, 0f, 0.1f));
        Assert.InRange(onNoise.Skip(5).Average(), 0f, 0.3f);              // steady hiss is not speech
        Assert.Throws<ArgumentException>(() => vad.SpeechProbability(new float[100]));
    }
}
