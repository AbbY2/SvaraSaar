using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SvaraSaar.Data;

/// <summary>One thing found for a question: a moment heard (with the lines around it), a note or a to-do.</summary>
public sealed record RecallPassage(
    string Kind,                 // "heard", "note", "todo"
    long ConversationId,
    DateOnly Day,
    DateTimeOffset? At,
    string? MeetingTitle,
    string Speaker,
    string Text,
    IReadOnlyList<string> Context,
    double Score)
{
    /// <summary>The transcript lines this covers (heard), or the note / to-do id: how word and meaning results are matched.</summary>
    public long FirstRef { get; init; }

    public long LastRef { get; init; }
}

/// <summary>
/// Finds what was said or written about a question across all meetings: ranked full-text matches (BM25 over the
/// encrypted FTS5 index, any word, prefix match) in transcripts, notes and to-dos, within a date range. Lines
/// spoken by a named person get a boost. Each heard match carries the lines said just before and after it.
/// </summary>
public sealed class MeetingRecall(SqliteConnection db, TimeZoneInfo? zone = null)
{
    private readonly TimeZoneInfo _zone = zone ?? TimeZoneInfo.Local;

    public IReadOnlyList<RecallPassage> Find(IReadOnlyCollection<string> terms, DateOnly from, DateOnly to,
        IReadOnlyCollection<string>? people = null, int limit = 30)
    {
        ArgumentNullException.ThrowIfNull(terms);
        var fts = string.Join(" OR ", terms.Select(t => t.Replace("\"", "", StringComparison.Ordinal)).Where(t => t.Length > 0).Distinct().Select(t => $"\"{t}\"*"));
        if (fts.Length == 0)
        {
            return [];
        }

        people ??= [];
        var found = new List<RecallPassage>();
        using (var cmd = Db.Command(db, """
            SELECT s.id, s.conversation_id, s.local_day, s.started_at, coalesce(sp.name, ''), s.source, s.text, c.title, bm25(segments_fts)
            FROM segments_fts JOIN segments s ON s.id = segments_fts.rowid
            JOIN conversations c ON c.id = s.conversation_id
            LEFT JOIN speakers sp ON sp.id = s.speaker_id
            WHERE segments_fts MATCH $q AND s.local_day >= $from AND s.local_day <= $to
            ORDER BY bm25(segments_fts) LIMIT $n
            """, null, ("$q", fts), ("$from", Db.Day(from)), ("$to", Db.Day(to)), ("$n", limit * 3)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                var speaker = r.GetString(4).Length > 0 ? r.GetString(4) : r.GetString(5) == "me" ? "me" : "call";
                var boost = people.Any(p => speaker.Contains(p, StringComparison.OrdinalIgnoreCase)) ? 1.5 : 1.0;
                found.Add(new RecallPassage("heard", r.GetInt64(1), Db.ReadDay(r.GetString(2)), Db.ReadTime(r.GetString(3)),
                    r.IsDBNull(7) ? null : r.GetString(7), speaker, r.GetString(6), [], -r.GetDouble(8) * boost) { FirstRef = r.GetInt64(0), LastRef = r.GetInt64(0) });
            }
        }

        // Notes and to-dos are already summarised in plain English, so a match there is worth a little more.
        foreach (var (table, fts5, textSql) in new[]
        {
            ("notes", "notes_fts", "n.title || ': ' || n.body"),
            ("todos", "todos_fts", "n.title || ' (owner: ' || n.owner || ')' || CASE WHEN n.detail <> '' THEN ': ' || n.detail ELSE '' END"),
        })
        {
            using var cmd = Db.Command(db, $"""
                SELECT n.id, n.conversation_id, n.local_day, {textSql}, c.title, bm25({fts5})
                FROM {fts5} JOIN {table} n ON n.id = {fts5}.rowid
                LEFT JOIN conversations c ON c.id = n.conversation_id
                WHERE {fts5} MATCH $q AND n.local_day >= $from AND n.local_day <= $to
                ORDER BY bm25({fts5}) LIMIT $n
                """, null, ("$q", fts), ("$from", Db.Day(from)), ("$to", Db.Day(to)), ("$n", limit));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var text = r.GetString(3);
                var boost = 1.2 * (people.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase)) ? 1.5 : 1.0);
                found.Add(new RecallPassage(table == "notes" ? "note" : "todo", r.IsDBNull(1) ? 0 : r.GetInt64(1), Db.ReadDay(r.GetString(2)), null,
                    r.IsDBNull(4) ? null : r.GetString(4), "", text, [], -r.GetDouble(5) * boost) { FirstRef = r.GetInt64(0), LastRef = r.GetInt64(0) });
            }
        }

        // Best first; one heard passage per 40 seconds of a conversation (the context covers the rest).
        var chosen = new List<RecallPassage>();
        foreach (var p in found.OrderByDescending(p => p.Score))
        {
            if (p.Kind == "heard" && chosen.Any(c => c.Kind == "heard" && c.ConversationId == p.ConversationId && Math.Abs((c.At!.Value - p.At!.Value).TotalSeconds) < 40))
            {
                continue;
            }

            chosen.Add(p);
            if (chosen.Count >= limit)
            {
                break;
            }
        }

        return [.. chosen.Select(p => p.Kind == "heard" ? p with { Context = Around(p.ConversationId, p.At!.Value) } : p)];
    }

    /// <summary>A meaning-search hit as a passage: the lines it covers, or the note / to-do. Null when it is gone.</summary>
    public RecallPassage? Passage(MeaningHit hit)
    {
        ArgumentNullException.ThrowIfNull(hit);
        var e = hit.Entry;
        if (e.Kind == "heard")
        {
            using var cmd = Db.Command(db, """
                SELECT s.id, s.started_at, coalesce(sp.name, ''), s.source, s.text, c.title FROM segments s
                JOIN conversations c ON c.id = s.conversation_id LEFT JOIN speakers sp ON sp.id = s.speaker_id
                WHERE s.conversation_id = $c
                  AND s.started_at >= (SELECT started_at FROM segments WHERE id = $a)
                  AND s.started_at <= (SELECT started_at FROM segments WHERE id = $b)
                ORDER BY s.started_at, s.id LIMIT 12
                """, null, ("$c", e.ConversationId), ("$a", e.RefId), ("$b", e.LastRefId));
            using var r = cmd.ExecuteReader();
            var lines = new List<string>();
            var texts = new List<string>();
            DateTimeOffset? at = null;
            string? title = null, speaker = null;
            while (r.Read())
            {
                var time = Db.ReadTime(r.GetString(1));
                at ??= time;
                var who = r.GetString(2).Length > 0 ? r.GetString(2) : r.GetString(3) == "me" ? "me" : "call";
                speaker ??= who;
                title ??= r.IsDBNull(5) ? null : r.GetString(5);
                lines.Add($"[{TimeZoneInfo.ConvertTime(time, _zone).ToString("HH:mm", CultureInfo.InvariantCulture)} {who}] {r.GetString(4)}");
                texts.Add(r.GetString(4));
            }

            return lines.Count == 0 ? null
                : new RecallPassage("heard", e.ConversationId ?? 0, e.Day, at, title, speaker ?? "", string.Join(' ', texts), lines, hit.Score)
                {
                    FirstRef = e.RefId, LastRef = e.LastRefId,
                };
        }

        var (table, textSql) = e.Kind == "note"
            ? ("notes", "n.title || ': ' || n.body")
            : ("todos", "n.title || ' (owner: ' || n.owner || ')' || CASE WHEN n.detail <> '' THEN ': ' || n.detail ELSE '' END");
        using (var cmd = Db.Command(db, $"SELECT {textSql}, c.title FROM {table} n LEFT JOIN conversations c ON c.id = n.conversation_id WHERE n.id = $id", null, ("$id", e.RefId)))
        using (var r = cmd.ExecuteReader())
        {
            return r.Read()
                ? new RecallPassage(e.Kind, e.ConversationId ?? 0, e.Day, null, r.IsDBNull(1) ? null : r.GetString(1), "", r.GetString(0), [], hit.Score)
                {
                    FirstRef = e.RefId, LastRef = e.RefId,
                }
                : null;
        }
    }

    /// <summary>The lines from 30 seconds before to 30 seconds after a moment, as "[10:01 Ravi] text".</summary>
    private List<string> Around(long conversationId, DateTimeOffset at)
    {
        using var cmd = Db.Command(db,
            "SELECT s.started_at, coalesce(sp.name, ''), s.source, s.text FROM segments s LEFT JOIN speakers sp ON sp.id = s.speaker_id " +
            "WHERE s.conversation_id = $c AND s.started_at >= $a AND s.started_at <= $b ORDER BY s.started_at, s.id LIMIT 8", null,
            ("$c", conversationId), ("$a", Db.Time(at.AddSeconds(-30))), ("$b", Db.Time(at.AddSeconds(30))));
        using var r = cmd.ExecuteReader();
        var lines = new List<string>();
        while (r.Read())
        {
            var time = TimeZoneInfo.ConvertTime(Db.ReadTime(r.GetString(0)), _zone).ToString("HH:mm", CultureInfo.InvariantCulture);
            var who = r.GetString(1).Length > 0 ? r.GetString(1) : r.GetString(2) == "me" ? "me" : "call";
            lines.Add($"[{time} {who}] {r.GetString(3)}");
        }

        return lines;
    }
}
