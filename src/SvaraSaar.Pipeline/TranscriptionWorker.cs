using SvaraSaar.Audio;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;
using SvaraSaar.Core.Text;
using SvaraSaar.Data;
using SvaraSaar.Speech;

namespace SvaraSaar.Pipeline;

/// <summary>A window failed to transcribe; its clips were set aside as ".failed".</summary>
public sealed record TranscriptionFailure(IReadOnlyList<QueuedClip> Clips, Exception Error);

/// <summary>One transcribed speech window, for the usage meter (counted on the day it was transcribed).</summary>
public sealed record SpeechUsage(string Engine, double AudioSeconds, DateTimeOffset At);

/// <summary>Speaker ID for the worker: fingerprints, the people registry and its settings.</summary>
public sealed record SpeakerTracking(ISpeakerEmbedder Embedder, SpeakerStore Store, SpeakerSettings Settings);

/// <summary>
/// Clip spool -> speech-to-text -> database. Packs same-source clips into one Whisper window, maps the
/// recognised segments back to their clips so every line keeps its real time, splits each clip into runs
/// of the same voice (when speaker ID is on), drops mic lines that echo the call, saves each line into its
/// conversation and then deletes (or keeps) the audio.
/// </summary>
public sealed class TranscriptionWorker(ClipSpool spool, SpeechRouter router, ConversationStore store, string? keepAudioDir = null, SpeakerTracking? speakers = null)
    : IDisposable
{
    private readonly SemaphoreSlim _wake = new(0);
    private readonly Dictionary<AudioSourceKind, long?> _lastSpeaker = [];
    private int _linesSinceEnrol;

    public event EventHandler<Segment>? LineSaved;

    public event EventHandler<TranscriptionFailure>? Failed;

    /// <summary>A speech window was transcribed: which engine and how much audio (for the usage meter).</summary>
    public event EventHandler<SpeechUsage>? Transcribed;

    /// <summary>Clips transcribed since start.</summary>
    public int ClipsDone { get; private set; }

    /// <summary>Seconds of audio transcribed and seconds spent, for the speed shown in status.</summary>
    public double AudioSeconds { get; private set; }

    public double WorkSeconds { get; private set; }

    public int QueueLength => spool.Count;

    /// <summary>
    /// Asked before each window: a reason to wait (for example "on battery"), or null to work. Clips stay
    /// safely in the spool meanwhile; capture is not affected.
    /// </summary>
    public Func<string?>? HoldReason { get; set; }

    /// <summary>Mask phone numbers, emails, PAN, Aadhaar, card numbers and OTPs before lines are saved.</summary>
    public bool Redact { get; set; } = true;

    /// <summary>Why the worker is waiting right now, or null when it is working or idle.</summary>
    public string? Held { get; private set; }

    public void Dispose() => _wake.Dispose();

    public void Wake() => _wake.Release();

    /// <summary>Work the spool until cancelled. Waits for <see cref="Wake"/> or polls every few seconds.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            Held = spool.Count > 0 ? HoldReason?.Invoke() : null;
            if (Held is not null)
            {
                try
                {
                    await _wake.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }

            var saved = await ProcessNextGroupAsync(cancellationToken).ConfigureAwait(false);
            if (saved is null)
            {
                try
                {
                    await _wake.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    /// <summary>Transcribe the next window. Returns the saved lines, or null when the spool is empty.</summary>
    public async Task<IReadOnlyList<Segment>?> ProcessNextGroupAsync(CancellationToken cancellationToken)
    {
        var group = ClipPacker.NextGroup(spool.Pending());
        if (group.Count == 0)
        {
            return null;
        }

        var started = DateTime.UtcNow;
        try
        {
            var (audio, spans) = Pack(group);
            var result = await router.TranscribeAsync(audio, cancellationToken).ConfigureAwait(false);
            Transcribed?.Invoke(this, new SpeechUsage(result.Engine, audio.Length / 16000.0, DateTimeOffset.Now));
            var perClip = group.Select(_ => new List<TranscribedSegment>()).ToArray();
            foreach (var s in result.Segments)
            {
                var mid = (s.Start + s.End) / 2;
                var i = Array.FindIndex(spans, sp => mid < sp.End + 0.2);
                perClip[i < 0 ? spans.Length - 1 : i].Add(s);
            }

            var saved = new List<Segment>();
            for (var i = 0; i < group.Count; i++)
            {
                foreach (var run in Runs(group[i].Source, audio, spans[i], perClip[i]))
                {
                    if (Save(group[i], spans[i], run, result.Language) is { } line)
                    {
                        saved.Add(line);
                        LineSaved?.Invoke(this, line);
                    }
                }

                ClipSpool.Complete(group[i], keepAudioDir);
                ClipsDone++;
                AudioSeconds += group[i].Duration.TotalSeconds;
            }

            MaybeEnrolMe(saved.Count);
            WorkSeconds += (DateTime.UtcNow - started).TotalSeconds;
            return saved;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // One bad window must never stop the queue: set it aside and go on.
        catch (Exception e)
#pragma warning restore CA1031
        {
            foreach (var clip in group)
            {
                if (File.Exists(clip.Path))
                {
                    ClipSpool.MarkFailed(clip);
                }
            }

            Failed?.Invoke(this, new TranscriptionFailure(group, e));
            return [];
        }
    }

    /// <summary>A run of segments said by one voice.</summary>
    private sealed record Run(long? SpeakerId, double? Score, List<TranscribedSegment> Segments);

    /// <summary>Split one clip's segments into runs of the same speaker (one run when speaker ID is off).</summary>
    private List<Run> Runs(AudioSourceKind source, float[] audio, (double Start, double End) span, List<TranscribedSegment> segments)
    {
        if (segments.Count == 0)
        {
            return [];
        }

        if (speakers is null)
        {
            return [new Run(null, null, segments)];
        }

        var previous = _lastSpeaker.GetValueOrDefault(source);
        (long? Id, double? Score) Identify(double from, double to)
        {
            var a = (int)(Math.Max(from, span.Start) * Segmenter.SampleRate);
            var b = (int)(Math.Min(to, span.End) * Segmenter.SampleRate);
            if (b <= a || speakers.Embedder.Embed(audio.AsSpan(a, b - a)) is not { } fingerprint)
            {
                return (null, null);
            }

            var (id, score) = speakers.Store.Identify(fingerprint, (b - a) / (double)Segmenter.SampleRate, previous, speakers.Settings);
            return (id, score);
        }

        var runs = new List<Run>();
        if (segments.Count == 1)
        {
            var (id, score) = Identify(span.Start, span.End);
            runs.Add(new Run(id ?? previous, score, segments));
        }
        else
        {
            var pending = new List<TranscribedSegment>();   // too short to recognise, before the first known voice
            foreach (var s in segments)
            {
                var (id, score) = Identify(s.Start, s.End);
                if (id is null)
                {
                    (runs.Count > 0 ? runs[^1].Segments : pending).Add(s);   // short phrase: same speaker as just before
                    if (runs.Count == 0 && pending[^1].End - pending[0].Start >= speakers.Settings.MinNewPersonSeconds)
                    {
                        // Several short phrases at the start add up to enough speech: recognise them together,
                        // so a first speaker's short sentences are not given to whoever speaks next.
                        var (blockId, blockScore) = Identify(pending[0].Start, pending[^1].End);
                        if (blockId is not null)
                        {
                            runs.Add(new Run(blockId, blockScore, [.. pending]));
                            previous = blockId;
                            pending.Clear();
                        }
                    }

                    continue;
                }

                previous = id;
                if (runs.Count > 0 && runs[^1].SpeakerId == id)
                {
                    runs[^1].Segments.Add(s);
                }
                else
                {
                    runs.Add(new Run(id, score, [s]));
                }
            }

            if (pending.Count > 0)
            {
                if (runs.Count > 0)
                {
                    runs[0].Segments.InsertRange(0, pending);
                }
                else
                {
                    var (id, score) = Identify(span.Start, span.End);
                    runs.Add(new Run(id ?? previous, score, pending));
                }
            }
        }

        _lastSpeaker[source] = runs[^1].SpeakerId ?? _lastSpeaker.GetValueOrDefault(source);
        return runs;
    }

    private Segment? Save(QueuedClip clip, (double Start, double End) span, Run run, string? language)
    {
        var segments = run.Segments;
        var text = TranscriptCleaner.Clean(string.Join(' ', segments.Select(s => s.Text.Trim())));
        if (text.Length == 0)
        {
            return null;
        }

        if (Redact)
        {
            text = Redactor.Redact(text);   // identifiers are masked before anything is stored
        }

        var start = clip.Start + TimeSpan.FromSeconds(Math.Max(0, segments[0].Start - span.Start));
        var end = clip.Start + TimeSpan.FromSeconds(Math.Max(0, segments[^1].End - span.Start));
        if (end > clip.End)
        {
            end = clip.End;
        }

        if (end < start)
        {
            end = start;
        }

        if (clip.Source == AudioSourceKind.Me && store.IsEchoOfCall(text, start, end))
        {
            return null;
        }

        return store.AddSegment(new NewSegment(start, end, clip.Source, text, language, segments.Average(s => s.AvgLogProb),
            run.SpeakerId, run.Score));
    }

    private void MaybeEnrolMe(int newLines)
    {
        if (speakers is null)
        {
            return;
        }

        _linesSinceEnrol += newLines;
        if (_linesSinceEnrol >= 10)
        {
            _linesSinceEnrol = 0;
            speakers.Store.MaybeEnrollMe(speakers.Settings.MyName);
        }
    }

    /// <summary>Join clips with 0.4 s of silence; returns the audio and each clip's span in seconds.</summary>
    private static (float[] Audio, (double Start, double End)[] Spans) Pack(IReadOnlyList<QueuedClip> group)
    {
        var gap = new float[(int)(ClipPacker.Spacing.TotalSeconds * Segmenter.SampleRate)];
        var parts = new List<float>();
        var spans = new (double, double)[group.Count];
        for (var i = 0; i < group.Count; i++)
        {
            var audio = ClipSpool.ReadAudio(group[i]);
            var start = parts.Count / (double)Segmenter.SampleRate;
            parts.AddRange(audio);
            spans[i] = (start, start + (audio.Length / (double)Segmenter.SampleRate));
            parts.AddRange(gap);
        }

        return (parts.ToArray(), spans);
    }
}
