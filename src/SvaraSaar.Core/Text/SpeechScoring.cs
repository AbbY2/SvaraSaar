namespace SvaraSaar.Core.Text;

/// <summary>Scores for the speech-to-text bench: word error rate, key-word recall and wrong-script share.</summary>
public static class SpeechScoring
{
    /// <summary>Word error rate: (substitutions + insertions + deletions) / reference words. 0 is perfect.</summary>
    public static double WordErrorRate(string reference, string hypothesis)
    {
        var r = Words(reference);
        var h = Words(hypothesis);
        if (r.Length == 0)
        {
            return h.Length == 0 ? 0 : 1;
        }

        var prev = new int[h.Length + 1];
        var cur = new int[h.Length + 1];
        for (var j = 0; j <= h.Length; j++)
        {
            prev[j] = j;
        }

        for (var i = 1; i <= r.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= h.Length; j++)
            {
                var cost = r[i - 1] == h[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + cost);
            }

            (prev, cur) = (cur, prev);
        }

        return (double)prev[h.Length] / r.Length;
    }

    /// <summary>How many key words (or phrases) appear in the hypothesis, as whole words, ignoring case.</summary>
    public static (int Found, int Total) KeywordRecall(IReadOnlyCollection<string> keywords, string hypothesis)
    {
        ArgumentNullException.ThrowIfNull(keywords);
        var hyp = " " + TextMatching.Normalize(hypothesis) + " ";
        var found = keywords.Count(k => hyp.Contains(" " + TextMatching.Normalize(k) + " ", StringComparison.Ordinal));
        return (found, keywords.Count);
    }

    /// <summary>Share of letters that are neither Latin nor Devanagari: a sign Whisper drifted into another script.</summary>
    public static double ForeignScriptShare(string text)
    {
        var letters = 0;
        var foreign = 0;
        foreach (var c in text ?? "")
        {
            if (!char.IsLetter(c))
            {
                continue;
            }

            letters++;
            var latin = c <= 'ɏ';
            var devanagari = c is >= 'ऀ' and <= 'ॿ';
            if (!latin && !devanagari)
            {
                foreign++;
            }
        }

        return letters == 0 ? 0 : (double)foreign / letters;
    }

    private static string[] Words(string text) =>
        TextMatching.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
