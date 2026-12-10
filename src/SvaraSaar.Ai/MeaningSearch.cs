using SvaraSaar.Data;

namespace SvaraSaar.Ai;

/// <summary>
/// Meaning search for Ask: finds what was said in other words ("budget" also finds "kharcha 5 lakh" and "बजट"),
/// in any of ~100 languages, with a small model on this PC. <see cref="IndexPending"/> keeps the vectors up to date;
/// <see cref="Find"/> answers a question; <see cref="Fuse"/> merges with the word search, so a result found both
/// ways ranks first and exact names or numbers still count.
/// </summary>
public sealed class MeaningSearch(MeaningIndexStore index, MeetingRecall recall, ITextEmbedder embedder)
{
    /// <summary>
    /// Below this similarity a piece is not about the question. Measured on SvaraSaar's Hinglish meeting questions:
    /// the best right answer scored 0.36-0.69, the best wrong one at most 0.35.
    /// </summary>
    public const float MinScore = 0.30f;

    /// <summary>Hits weaker than this share of the best one are dropped: they are only loosely related.</summary>
    public const float Ratio = 0.75f;

    /// <summary>
    /// The best hit must stand out from the rest (ranks 4-10) by this much, or there is no confident match and
    /// meaning search returns nothing. Measured: answerable questions 0.24-0.55; a question with no match 0.17.
    /// </summary>
    public const float MinGap = 0.20f;

    /// <summary>Lines must be quiet this long before they are indexed, so a live call is not re-indexed every minute.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(2);

    /// <summary>The model and glossary the vectors were made with; vectors made otherwise are never compared and get remade.</summary>
    public string Model => $"{embedder.Model}+{Core.Text.HinglishGloss.Version}";

    /// <summary>Embed up to <paramref name="max"/> new or changed pieces. Returns (indexed, still waiting).</summary>
    public (int Indexed, int Waiting) IndexPending(DateTimeOffset now, int max, CancellationToken cancellationToken)
    {
        index.RemoveOrphans();
        var pending = index.Pending(Model, now - Settle);
        var batch = pending.Take(max).ToList();
        foreach (var group in batch.Chunk(32))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var vectors = embedder.Embed([.. group.Select(p => Core.Text.HinglishGloss.Expand(p.Text))], isQuery: false);
            for (var i = 0; i < group.Length; i++)
            {
                index.Upsert(group[i], Model, vectors[i]);
            }
        }

        return (batch.Count, pending.Count - batch.Count);
    }

    public int Indexed => index.Count(Model);

    /// <summary>Pieces close in meaning to the question, best first, as passages (with the lines they cover).</summary>
    public IReadOnlyList<RecallPassage> Find(string question, DateOnly from, DateOnly to, int limit = 20)
    {
        var query = embedder.Embed([Core.Text.HinglishGloss.Expand(question)], isQuery: true)[0];
        var hits = index.Search(query, Model, from, to, limit * 2);
        if (hits.Count == 0)
        {
            return [];
        }

        // With enough pieces to compare, a best hit that hardly stands out means nothing really matches.
        if (hits.Count >= 6 && hits[0].Score - hits.Skip(3).Take(7).Average(h => h.Score) < MinGap)
        {
            return [];
        }

        var floor = Math.Max(MinScore, hits[0].Score * Ratio);
        return [.. hits.Where(h => h.Score >= floor).Take(limit).Select(recall.Passage).OfType<RecallPassage>()];
    }

    /// <summary>
    /// Reciprocal rank fusion of the word and meaning results: each list adds 1/(60 + rank). A word match inside a
    /// meaning piece (same lines, note or to-do) counts once, kept as the piece, which shows more of what was said.
    /// </summary>
    public static IReadOnlyList<RecallPassage> Fuse(IReadOnlyList<RecallPassage> words, IReadOnlyList<RecallPassage> meanings, int limit = 30)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(meanings);
        const double K = 60;
        var fused = new List<(RecallPassage Passage, double Score)>();
        for (var i = 0; i < meanings.Count; i++)
        {
            fused.Add((meanings[i], 1 / (K + i + 1)));
        }

        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            var match = fused.FindIndex(f => Covers(f.Passage, w));
            if (match >= 0)
            {
                fused[match] = (fused[match].Passage, fused[match].Score + (1 / (K + i + 1)));
            }
            else
            {
                fused.Add((w, 1 / (K + i + 1)));
            }
        }

        return [.. fused.OrderByDescending(f => f.Score).Take(limit).Select(f => f.Passage with { Score = f.Score })];
    }

    private static bool Covers(RecallPassage piece, RecallPassage word) =>
        piece.Kind == word.Kind && piece.ConversationId == word.ConversationId &&
        word.FirstRef >= piece.FirstRef && word.FirstRef <= piece.LastRef;
}
