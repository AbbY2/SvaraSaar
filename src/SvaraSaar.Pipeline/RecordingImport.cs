using SvaraSaar.Audio;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.Pipeline;

public sealed record RecordingImportResult(string File, TimeSpan Length, int SpeechClips, double SpeechSeconds, DateTimeOffset Start);

/// <summary>
/// Import a recording (PA's add-audio): the file goes through the same speech detection as live audio and its
/// clips join the normal queue, stamped with the time it was really recorded. Speech-to-text, speaker names,
/// redaction and notes then happen exactly as for a call. The file itself is never changed or kept.
/// </summary>
public static class RecordingImport
{
    public static RecordingImportResult Run(string path, DateTimeOffset recordedAt, IVoiceActivityDetector vad, ClipSpool spool, CaptureSettings capture,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spool);
        var length = AudioFiles.Duration(path);
        var segmenter = new Segmenter(AudioSourceKind.Call, vad, capture);
        var clips = 0;
        double speech = 0;
        void Queue(IReadOnlyList<Utterance> utterances)
        {
            foreach (var u in utterances)
            {
                spool.Enqueue(u);
                clips++;
                speech += u.Audio.Length / (double)Segmenter.SampleRate;
            }
        }

        AudioFiles.Read16kMono(path, (samples, endsAt) =>
        {
            Queue(segmenter.Feed(samples, recordedAt + endsAt));
            if (length > TimeSpan.Zero)
            {
                progress?.Report(Math.Min(1, endsAt / length));
            }
        }, cancellationToken);
        Queue(segmenter.Flush());
        progress?.Report(1);
        return new RecordingImportResult(Path.GetFileName(path), length, clips, speech, recordedAt);
    }
}
