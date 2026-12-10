using SvaraSaar.Core.Settings;

namespace SvaraSaar.Core.Speakers;

/// <summary>A known voice: its mean fingerprint (unit length) and how many sure matches built it.</summary>
public sealed record VoiceProfile(long Id, float[] Centroid, int Samples);

/// <summary>What to do with one fingerprint.</summary>
public sealed record MatchDecision(long? SpeakerId, double Score, bool CreateNew, bool RefineCentroid);

/// <summary>
/// Who is speaking, from a voice fingerprint (rules measured in PA on Hindi and English speech):
/// cosine similarity against every known voice; the person who spoke just before gets a small bonus so
/// names do not flicker; a new person is created only from enough clear speech; a short unclear piece goes
/// to the closest known voice (or stays with the previous speaker); only very sure matches refine a centroid.
/// </summary>
public static class SpeakerMatcher
{
    private const double RefineMargin = 0.08;
    private const double ShortPieceSlack = 0.2;

    public static MatchDecision Decide(IReadOnlyList<VoiceProfile> known, float[] fingerprint, double seconds, long? previousId, SpeakerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(fingerprint);
        ArgumentNullException.ThrowIfNull(settings);
        VoiceProfile? best = null;
        var bestScore = -1.0;
        foreach (var voice in known)
        {
            var score = Cosine(voice.Centroid, fingerprint) + (voice.Id == previousId ? settings.StayBonus : 0);
            if (score > bestScore)
            {
                best = voice;
                bestScore = score;
            }
        }

        if (best is not null && bestScore >= settings.MatchThreshold)
        {
            return new MatchDecision(best.Id, bestScore, false, bestScore >= settings.MatchThreshold + RefineMargin);
        }

        if (seconds >= settings.MinNewPersonSeconds)
        {
            return new MatchDecision(null, bestScore, true, false);
        }

        // Too short to be sure and to start a new person.
        return best is not null && bestScore >= settings.MatchThreshold - ShortPieceSlack
            ? new MatchDecision(best.Id, bestScore, false, false)
            : new MatchDecision(previousId, bestScore, false, false);
    }

    /// <summary>Running mean that keeps adapting slowly (weight capped at 50 samples), kept at unit length.</summary>
    public static float[] Refine(float[] centroid, int samples, float[] fingerprint)
    {
        ArgumentNullException.ThrowIfNull(centroid);
        ArgumentNullException.ThrowIfNull(fingerprint);
        var w = Math.Min(Math.Max(samples, 1), 50);
        var result = new float[centroid.Length];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = (centroid[i] * w) + fingerprint[i];
        }

        return Normalize(result);
    }

    public static double Cosine(float[] a, float[] b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }

        return na == 0 || nb == 0 ? 0 : dot / Math.Sqrt(na * nb);
    }

    public static float[] Normalize(float[] v)
    {
        ArgumentNullException.ThrowIfNull(v);
        var n = Math.Sqrt(v.Sum(x => (double)x * x));
        return n == 0 ? v : [.. v.Select(x => (float)(x / n))];
    }
}
