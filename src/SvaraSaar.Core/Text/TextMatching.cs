using System.Text.RegularExpressions;

namespace SvaraSaar.Core.Text;

/// <summary>Normalising and fuzzy matching for titles and evidence quotes (English, Hindi, Hinglish).</summary>
public static partial class TextMatching
{
    /// <summary>Lower case, punctuation to spaces. Devanagari letters and vowel signs stay whole.</summary>
    public static string Normalize(string? text) =>
        string.IsNullOrEmpty(text) ? "" : NonWord().Replace(text.ToLowerInvariant(), " ").Trim();

    /// <summary>Similarity of two titles: the higher of character similarity and word overlap.</summary>
    public static double Similar(string? a, string? b)
    {
        var na = Normalize(a);
        var nb = Normalize(b);
        if (na.Length == 0 || nb.Length == 0)
        {
            return 0.0;
        }

        var seq = SequenceRatio.Ratio(na, nb);
        var wa = na.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var wb = nb.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var union = wa.Union(wb).Count();
        var jaccard = (double)wa.Intersect(wb).Count() / Math.Max(1, union);
        return Math.Max(seq, jaccard);
    }

    /// <summary>
    /// True when an AI-provided evidence quote appears in the transcript: exactly after normalising,
    /// or as a fuzzy match against any same-length window of words (speech-to-text and the quote often
    /// differ in small words).
    /// </summary>
    public static bool QuoteFound(string? quote, string? transcript, double threshold = 0.8)
    {
        var q = Normalize(quote);
        var t = Normalize(transcript);
        if (q.Length == 0)
        {
            return false;
        }

        if (t.Contains(q, StringComparison.Ordinal))
        {
            return true;
        }

        var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var n = q.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        for (var i = 0; i < Math.Max(1, words.Length - n + 1); i++)
        {
            var window = string.Join(' ', words.Skip(i).Take(n));
            if (SequenceRatio.Ratio(q, window) > threshold)
            {
                return true;
            }
        }

        return false;
    }

    // \w in .NET already includes Unicode letters and nonspacing marks; the explicit Devanagari block
    // also keeps spacing vowel signs (category Mc) such as the "aa" matra. The danda and double danda
    // (U+0964, U+0965) are punctuation, not letters, so they are left out (PA's pattern kept them).
    [GeneratedRegex(@"[^\wऀ-ॣ०-ॿ]+")]
    private static partial Regex NonWord();
}
