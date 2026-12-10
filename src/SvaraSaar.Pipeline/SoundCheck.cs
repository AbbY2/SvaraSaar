using System.Globalization;
using SvaraSaar.Audio;
using SvaraSaar.Core.Meetings;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;
using SvaraSaar.Speech;

namespace SvaraSaar.Pipeline;

/// <summary>One piece of speech the sound check heard.</summary>
public sealed record SoundCheckPiece(string Text, string? Language, double AvgLogProb);

public enum SoundVerdict
{
    /// <summary>The microphone delivered (almost) no sound: muted, wrong device or blocked.</summary>
    Silent,

    /// <summary>There was sound but no speech was found in it.</summary>
    NoSpeech,

    /// <summary>Speech was written down, but Whisper was unsure of it.</summary>
    Unclear,

    /// <summary>
    /// The call language is fixed, and Whisper, left to detect it, heard another one. Found live: forced Hindi wrote
    /// an English sentence as confident (log-prob above -1) but garbled Devanagari, so confidence alone misses it.
    /// </summary>
    WrongLanguage,

    Good,
}

/// <summary>What the sound check heard, how sure Whisper was, and what to do about it.</summary>
public sealed record SoundCheckResult(double Seconds, double SpeechSeconds, float Peak, IReadOnlyList<SoundCheckPiece> Pieces, string Engine, TimeSpan Took)
{
    /// <summary>The fixed call language ("" = detected for each piece).</summary>
    public string CallLanguage { get; init; } = "";

    /// <summary>With a fixed call language: the same speech with the language detected instead.</summary>
    public IReadOnlyList<SoundCheckPiece> Detected { get; init; } = [];

    public string Text => string.Join(" ", Pieces.Select(p => p.Text)).Trim();

    public string DetectedText => string.Join(" ", Detected.Select(p => p.Text)).Trim();

    /// <summary>The language Whisper hears when left to detect it, when that was checked.</summary>
    public string? DetectedLanguage => SoundCheck.MainLanguage(Detected);

    /// <summary>Mean log-probability over the pieces, weighted by text length (0 = sure).</summary>
    public double Confidence => SoundCheck.Confidence(Pieces);

    public SoundVerdict Verdict => SoundCheck.Judge(Peak, SpeechSeconds, Pieces) is var v && v == SoundVerdict.Good && SoundCheck.IsOtherLanguage(CallLanguage, DetectedLanguage)
        ? SoundVerdict.WrongLanguage
        : v;

    public IReadOnlyList<string> Languages => [.. Pieces.Select(p => p.Language).OfType<string>().Where(l => l.Length > 0).Distinct()];
}

/// <summary>Which call apps hold the microphone now, and which other apps do (candidates for the call-app list).</summary>
public sealed record MicApps(IReadOnlyList<CallAppUse> Calls, IReadOnlyList<string> Others);

/// <summary>
/// The sound check in Settings: a few seconds from the microphone, run through the same speech detection and
/// Whisper (language and model) as live calls, judged, and explained. Nothing is saved. Also says which apps use
/// the microphone right now, so "my call is on but nothing is written" can be told apart from "my app is not known".
/// </summary>
public static class SoundCheck
{
    /// <summary>Below this peak (about -40 dBFS) the microphone is as good as silent.</summary>
    public const float SilentPeak = 0.01f;

    /// <summary>Whisper's own "unsure" line (its log-probability fallback threshold).</summary>
    public const double UnsureLogProb = -1.0;

    public static double Confidence(IReadOnlyList<SoundCheckPiece> pieces)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        var weight = pieces.Sum(p => Math.Max(1, p.Text.Length));
        return weight == 0 ? 0 : pieces.Sum(p => p.AvgLogProb * Math.Max(1, p.Text.Length)) / weight;
    }

    public static SoundVerdict Judge(float peak, double speechSeconds, IReadOnlyList<SoundCheckPiece> pieces)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        if (peak < SilentPeak)
        {
            return SoundVerdict.Silent;
        }

        if (speechSeconds < 0.5 || pieces.All(p => p.Text.Trim().Length == 0))
        {
            return SoundVerdict.NoSpeech;
        }

        return Confidence(pieces) < UnsureLogProb ? SoundVerdict.Unclear : SoundVerdict.Good;
    }

    /// <summary>The language of most of the text (by length), or null.</summary>
    public static string? MainLanguage(IReadOnlyList<SoundCheckPiece> pieces) =>
        pieces.Where(p => p.Language is { Length: > 0 } and not "auto")
              .GroupBy(p => p.Language!, StringComparer.OrdinalIgnoreCase)
              .OrderByDescending(g => g.Sum(p => p.Text.Length))
              .Select(g => g.Key.ToLowerInvariant())
              .FirstOrDefault();

    /// <summary>True when a call language is fixed and Whisper detected a different one.</summary>
    public static bool IsOtherLanguage(string callLanguage, string? detected) =>
        callLanguage is { Length: > 0 } && detected is { Length: > 0 } && !callLanguage.Equals(detected, StringComparison.OrdinalIgnoreCase);

    /// <summary>"English" for "en", and so on (the code itself when unknown).</summary>
    public static string LanguageName(string code)
    {
        try
        {
            return code.Length == 0 ? "detected" : CultureInfo.GetCultureInfo(code).EnglishName;
        }
        catch (CultureNotFoundException)
        {
            return code;
        }
    }

    /// <summary>What the verdict means and what to try, in plain words.</summary>
    public static string Advice(SoundCheckResult result, string language)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Verdict switch
        {
            SoundVerdict.Silent => "The microphone gave almost no sound. Check that it is not muted (keyboard key or Windows sound settings), " +
                                   "that the right microphone is the Windows default, and that Settings > Privacy > Microphone allows desktop apps.",
            SoundVerdict.NoSpeech => "There was sound, but no speech in it. Speak a little louder or closer, for the whole time.",
            SoundVerdict.WrongLanguage => $"Your calls are set to {LanguageName(result.CallLanguage)}, but this sounded like {LanguageName(result.DetectedLanguage ?? "")}, " +
                                          "so the text above may be garbled. Choose \"Mixed: detect for each piece\" as the language of your calls " +
                                          $"(then save and restart). With detection it reads: \"{result.DetectedText}\"",
            SoundVerdict.Unclear => language.Length > 0
                ? "Whisper was unsure of what it heard. If you speak more than one language in calls, choose \"Mixed: detect for each piece\" " +
                  "as the language of your calls; a larger speech model also helps."
                : "Whisper was unsure of what it heard. Try a larger speech model, or speak closer to the microphone.",
            _ => "Good: this is how your side of a call will be written down.",
        };
    }

    public static float Peak(ReadOnlySpan<float> audio)
    {
        var peak = 0f;
        foreach (var s in audio)
        {
            peak = Math.Max(peak, Math.Abs(s));
        }

        return peak;
    }

    /// <summary>Find the speech in the recording and transcribe it with the call language, like a live call.</summary>
    public static async Task<SoundCheckResult> RunAsync(float[] audio, IVoiceActivityDetector vad, SpeechRouter router, CaptureSettings capture, CancellationToken cancellationToken,
        string callLanguage = "")
    {
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(capture);
        var started = DateTimeOffset.UtcNow;
        var segmenter = new Segmenter(AudioSourceKind.Me, vad, capture with { MinSpeechMs = Math.Min(capture.MinSpeechMs, 400) });
        var speech = segmenter.Feed(audio, started).Concat(segmenter.Flush()).ToList();
        var pieces = new List<SoundCheckPiece>();
        var detected = new List<SoundCheckPiece>();
        var engine = "";
        foreach (var clip in speech)
        {
            var result = await router.TranscribeAsync(clip.Audio, null, cancellationToken).ConfigureAwait(false);
            engine = result.Engine;
            pieces.AddRange(Pieces(result));
            if (callLanguage.Length > 0)
            {
                // Same speech, language left to Whisper: catches a fixed language that does not match the speaker.
                detected.AddRange(Pieces(await router.TranscribeAsync(clip.Audio, "auto", cancellationToken).ConfigureAwait(false)));
            }
        }

        return new SoundCheckResult(audio.Length / (double)Segmenter.SampleRate, speech.Sum(c => c.Audio.Length) / (double)Segmenter.SampleRate,
            Peak(audio), pieces, engine, DateTimeOffset.UtcNow - started)
        {
            CallLanguage = callLanguage,
            Detected = detected,
        };

        static IEnumerable<SoundCheckPiece> Pieces(TranscriptionResult r) =>
            r.Segments.Where(s => s.Text.Trim().Length > 0).Select(s => new SoundCheckPiece(s.Text.Trim(), r.Language, s.AvgLogProb));
    }

    /// <summary>Call apps using the microphone now, and the other apps that do (not on the call-app list).</summary>
    public static MicApps WhoUsesTheMic(IReadOnlyCollection<string> callApps)
    {
        var probe = new MicUsageProbe(callApps);
        var calls = probe.CallAppsUsingMic();
        var table = ProcessTree.Snapshot();
        var others = MicUsageProbe.ActiveMicUsers()
            .Where(u => ProcessTree.CallAppRoot(u.ProcessId, table, callApps) is null)
            .Select(u => u.ProcessName)
            .Where(n => n is { Length: > 0 } and not "?" && !n.Equals("svarasaar", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new MicApps(calls, others);
    }

    /// <summary>"Zoom is using the microphone: notes would start." and the like.</summary>
    public static string Describe(MicApps apps, string sessionReason)
    {
        ArgumentNullException.ThrowIfNull(apps);
        var lines = new List<string>();
        if (apps.Calls.Count > 0)
        {
            lines.Add($"{string.Join(", ", apps.Calls.Select(c => c.AppName))} is using the microphone: SvaraSaar sees the call.");
        }
        else
        {
            lines.Add("No call app is using the microphone right now. Join a call (or a test call) and run the check again to see it spotted.");
        }

        if (apps.Others.Count > 0)
        {
            lines.Add($"Also using the microphone, but not on the call-app list: {string.Join(", ", apps.Others)}. " +
                      "If you take calls in it, add it as a call app.");
        }

        lines.Add($"Right now SvaraSaar is: {sessionReason}.");
        return string.Join("\n", lines);
    }

    public static string Summary(SoundCheckResult r) => string.Format(CultureInfo.InvariantCulture,
        "{0:0.#} s recorded, {1:0.#} s of speech, written in {2:0.#} s with {3}{4}.",
        r.Seconds, r.SpeechSeconds, r.Took.TotalSeconds, r.Engine.Length > 0 ? r.Engine : "no engine (no speech)",
        r.Languages.Count > 0 ? ", language " + string.Join(" + ", r.Languages) : "");
}
