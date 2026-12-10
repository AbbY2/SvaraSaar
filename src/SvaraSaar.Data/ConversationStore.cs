using System.Globalization;
using Microsoft.Data.Sqlite;
using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.Data;

/// <summary>A transcript line to store. The store decides which conversation it joins.</summary>
public sealed record NewSegment(
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    AudioSourceKind Source,
    string Text,
    string? Language = null,
    double? AvgLogProb = null,
    long? SpeakerId = null,
    double? SpeakerScore = null,
    string? SourceApp = null);

public sealed record SearchHit(string Kind, long Id, string Text, DateOnly LocalDay);

/// <summary>One transcript line for display, with the speaker's current name ("" when unknown).</summary>
public sealed record TranscriptLine(long Id, DateTimeOffset At, string Speaker, AudioSourceKind Source, string Text, long ConversationId, long? SpeakerId = null,
    bool Highlighted = false);

/// <summary>Conversations and transcript lines: grouping, closing idle talk, transcripts and search.</summary>
public sealed class ConversationStore
{
    private readonly SqliteConnection _db;
    private readonly ConversationSettings _settings;
    private readonly TimeZoneInfo _zone;

    public ConversationStore(SqliteConnection db, ConversationSettings settings, TimeZoneInfo? zone = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _zone = zone ?? TimeZoneInfo.Local;
    }

    /// <summary>Store one line and attach it to the latest conversation, or start a new one.</summary>
    public Segment AddSegment(NewSegment line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var day = Db.Day(LocalDay(line.StartedAt));
        using var tx = _db.BeginTransaction();

        long? conversationId = null;
        using (var last = Db.Command(_db,
            "SELECT id, started_at, ended_at FROM conversations WHERE status IN ('open','ended') " +
            "ORDER BY ended_at DESC LIMIT 1", tx))
        using (var r = last.ExecuteReader())
        {
            if (r.Read() && ConversationGrouping.Continues(
                    Db.ReadTime(r.GetString(1)), Db.ReadTime(r.GetString(2)), line.StartedAt,
                    _settings.GapMinutes, _settings.MaxPartMinutes))
            {
                conversationId = r.GetInt64(0);
            }
        }

        if (conversationId is { } id)
        {
            using var update = Db.Command(_db,
                "UPDATE conversations SET ended_at = max(ended_at, $end), status = 'open' WHERE id = $id", tx,
                ("$end", Db.Time(line.EndedAt)), ("$id", id));
            update.ExecuteNonQuery();
        }
        else
        {
            using var insert = Db.Command(_db,
                "INSERT INTO conversations(local_day, started_at, ended_at, source_app) VALUES ($day, $start, $end, $app) " +
                "RETURNING id", tx,
                ("$day", day), ("$start", Db.Time(line.StartedAt)), ("$end", Db.Time(line.EndedAt)), ("$app", line.SourceApp));
            conversationId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        using var add = Db.Command(_db,
            "INSERT INTO segments(conversation_id, local_day, started_at, ended_at, source, source_app, text, lang, " +
            "avg_logprob, speaker_id, speaker_score) VALUES ($conv, $day, $start, $end, $source, $app, $text, $lang, " +
            "$logp, $speaker, $score) RETURNING id", tx,
            ("$conv", conversationId), ("$day", day), ("$start", Db.Time(line.StartedAt)), ("$end", Db.Time(line.EndedAt)),
            ("$source", SourceText(line.Source)), ("$app", line.SourceApp), ("$text", line.Text), ("$lang", line.Language),
            ("$logp", line.AvgLogProb), ("$speaker", line.SpeakerId), ("$score", line.SpeakerScore));
        var segmentId = Convert.ToInt64(add.ExecuteScalar(), CultureInfo.InvariantCulture);
        tx.Commit();

        return new Segment(segmentId, conversationId.Value, line.StartedAt, line.EndedAt, line.Source, line.Text,
            line.Language, line.AvgLogProb, line.SpeakerId, line.SpeakerScore, line.SourceApp);
    }

    /// <summary>Mark open conversations as ended when nothing was said for the gap time.</summary>
    public int CloseIdle(DateTimeOffset now)
    {
        using var cmd = Db.Command(_db,
            "UPDATE conversations SET status = 'ended' WHERE status = 'open' AND ended_at < $cutoff", null,
            ("$cutoff", Db.Time(now - TimeSpan.FromMinutes(_settings.GapMinutes))));
        return cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Without headphones the microphone also hears the call. True when a mic line matches a call line
    /// heard at an overlapping time, so the mic copy can be dropped. A stop-gap until acoustic echo
    /// cancellation runs before speech-to-text.
    /// </summary>
    public bool IsEchoOfCall(string micText, DateTimeOffset start, DateTimeOffset end, double threshold = 0.6)
    {
        ArgumentNullException.ThrowIfNull(micText);
        using var cmd = Db.Command(_db,
            "SELECT text FROM segments WHERE source = 'call' AND started_at <= $end AND ended_at >= $start", null,
            ("$start", Db.Time(start.AddSeconds(-2))), ("$end", Db.Time(end.AddSeconds(2))));
        using var r = cmd.ExecuteReader();
        var mic = micText.ToLowerInvariant();
        while (r.Read())
        {
            if (Core.Text.SequenceRatio.Ratio(mic, r.GetString(0).ToLowerInvariant()) > threshold)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Conversations waiting for notes (ended or failed), oldest first; optionally one day only.</summary>
    public IReadOnlyList<Conversation> AwaitingNotes(DateOnly? localDay = null) =>
        ListWhere("status IN ('ended','error') AND ($day IS NULL OR local_day = $day)", ("$day", localDay is { } d ? Db.Day(d) : null));

    /// <summary>
    /// After a crash or forced exit: conversations that were being turned into notes go back to "ended", so they
    /// are processed again. Returns how many were reset.
    /// </summary>
    public int RecoverInterrupted()
    {
        using var cmd = Db.Command(_db, "UPDATE conversations SET status = 'ended' WHERE status = 'processing'", null);
        return cmd.ExecuteNonQuery();
    }

    public void SetStatus(long id, ConversationStatus status, string? error = null)
    {
        using var cmd = Db.Command(_db, "UPDATE conversations SET status = $s, error = $e WHERE id = $id", null,
            ("$s", Db.EnumText(status)), ("$e", error), ("$id", id));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Save what the note-maker said about the conversation as a whole.</summary>
    public void SaveResult(long id, string title, string summary, IReadOnlyList<string> people, string project,
        ConversationCategory category, ConversationStatus status, IReadOnlyList<string> points)
    {
        using var cmd = Db.Command(_db,
            "UPDATE conversations SET title = $t, summary = $s, people = $pe, project = $p, category = $c, status = $st, error = NULL, " +
            "processed_at = $now, points = $pts WHERE id = $id", null,
            ("$t", title), ("$s", summary), ("$pe", Db.Json(people)), ("$p", project), ("$c", Db.EnumText(category)),
            ("$st", Db.EnumText(status)), ("$now", Db.Time(DateTimeOffset.UtcNow)), ("$pts", Db.Json(points)), ("$id", id));
        cmd.ExecuteNonQuery();
    }

    public int WordCount(long conversationId)
    {
        using var cmd = Db.Command(_db, "SELECT text FROM segments WHERE conversation_id = $id", null, ("$id", conversationId));
        using var r = cmd.ExecuteReader();
        var words = 0;
        while (r.Read())
        {
            words += r.GetString(0).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        }

        return words;
    }

    /// <summary>Delete the transcript lines of a conversation (office-only mode for personal talk).</summary>
    public void DeleteTranscript(long conversationId)
    {
        using var cmd = Db.Command(_db, "DELETE FROM segments WHERE conversation_id = $id", null, ("$id", conversationId));
        cmd.ExecuteNonQuery();
    }

    /// <summary>A title you typed for the meeting. Re-making the notes may give it a new one.</summary>
    public bool Rename(long conversationId, string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        using var cmd = Db.Command(_db, "UPDATE conversations SET title = $t WHERE id = $id", null, ("$t", title.Trim()), ("$id", conversationId));
        return cmd.ExecuteNonQuery() == 1;
    }

    /// <summary>
    /// Delete one meeting: its transcript lines, starred moments and meaning-search vectors go with it. Its notes and
    /// to-dos stay (no longer linked to a meeting) unless <paramref name="withNotes"/>; your open to-dos from it are
    /// removed only then. In compliance mode every deleted line, note and to-do is recorded in the audit trail.
    /// </summary>
    public bool Delete(long conversationId, bool withNotes)
    {
        using var tx = _db.BeginTransaction();
        int Run(string sql)
        {
            using var cmd = Db.Command(_db, sql, tx, ("$id", conversationId));
            return cmd.ExecuteNonQuery();
        }

        if (withNotes)
        {
            Run("DELETE FROM meaning_index WHERE (kind = 'note' AND ref_id IN (SELECT id FROM notes WHERE conversation_id = $id)) " +
                "OR (kind = 'todo' AND ref_id IN (SELECT id FROM todos WHERE conversation_id = $id))");
            Run("DELETE FROM notes WHERE conversation_id = $id");
            Run("DELETE FROM todos WHERE conversation_id = $id");
        }

        Run("DELETE FROM meaning_index WHERE kind = 'heard' AND conversation_id = $id");
        Run("DELETE FROM segments WHERE conversation_id = $id");
        var gone = Run("DELETE FROM conversations WHERE id = $id") == 1;
        tx.Commit();
        return gone;
    }

    /// <summary>The meeting just before this one on the same day (for "Merge with the meeting before"), or null.</summary>
    public Conversation? MeetingBefore(long conversationId) =>
        GetConversation(conversationId) is { } c
            ? ListWhere("local_day = $day AND started_at < $start AND id <> $id",
                ("$day", Db.Day(c.LocalDay)), ("$start", Db.Time(c.StartedAt)), ("$id", c.Id)).LastOrDefault()
            : null;

    /// <summary>
    /// One call split in two by a long pause: <paramref name="laterId"/>'s transcript, starred moments, notes, to-dos
    /// and topic sections move to <paramref name="earlierId"/>, which then spans both and is marked "ended" so its
    /// notes are made again from the whole transcript (notes you added yourself stay). The later meeting is removed.
    /// </summary>
    public bool Merge(long earlierId, long laterId)
    {
        if (earlierId == laterId || GetConversation(earlierId) is not { } a || GetConversation(laterId) is not { } b)
        {
            return false;
        }

        using var tx = _db.BeginTransaction();
        void Run(string sql, params (string, object?)[] args)
        {
            using var cmd = Db.Command(_db, sql, tx, [("$a", earlierId), ("$b", laterId), .. args]);
            cmd.ExecuteNonQuery();
        }

        foreach (var table in (string[])["segments", "notes", "todos", "topic_updates", "meaning_index"])
        {
            Run($"UPDATE {table} SET conversation_id = $a WHERE conversation_id = $b");
        }

        var start = a.StartedAt < b.StartedAt ? a.StartedAt : b.StartedAt;
        var end = a.EndedAt > b.EndedAt ? a.EndedAt : b.EndedAt;
        Run("UPDATE conversations SET started_at = $s, ended_at = $e, status = 'ended', error = NULL, " +
            "title = coalesce(title, (SELECT title FROM conversations WHERE id = $b)), " +
            "source_app = coalesce(source_app, (SELECT source_app FROM conversations WHERE id = $b)) WHERE id = $a",
            ("$s", Db.Time(start)), ("$e", Db.Time(end)));
        Run("DELETE FROM conversations WHERE id = $b");
        tx.Commit();
        return true;
    }

    /// <summary>
    /// Two calls recorded as one: the line <paramref name="fromSegmentId"/> and every line after it (with their stars)
    /// become a new meeting. Both meetings are marked "ended" so their notes are made again, each from its own
    /// transcript (notes and to-dos you added yourself stay with the first). Returns the new meeting's id, or null when
    /// the line is the first of its meeting or does not exist.
    /// </summary>
    public long? Split(long fromSegmentId)
    {
        using var tx = _db.BeginTransaction();
        long? Scalar(string sql, params (string, object?)[] args)
        {
            using var cmd = Db.Command(_db, sql, tx, args);
            var v = cmd.ExecuteScalar();
            return v is null or DBNull ? null : Convert.ToInt64(v, CultureInfo.InvariantCulture);
        }

        void Run(string sql, params (string, object?)[] args)
        {
            using var cmd = Db.Command(_db, sql, tx, args);
            cmd.ExecuteNonQuery();
        }

        if (Scalar("SELECT conversation_id FROM segments WHERE id = $s", ("$s", fromSegmentId)) is not { } oldId)
        {
            return null;
        }

        // "From this line on" in transcript order: later start, or the same start and a later id.
        const string Moving = "conversation_id = $old AND (started_at > (SELECT started_at FROM segments WHERE id = $s) " +
                              "OR (started_at = (SELECT started_at FROM segments WHERE id = $s) AND id >= $s))";
        (string, object?)[] args = [("$old", oldId), ("$s", fromSegmentId)];
        if (Scalar($"SELECT count(*) FROM segments WHERE conversation_id = $old AND NOT ({Moving})", args) == 0)
        {
            return null;        // the first line: nothing would be left behind
        }

        var newId = Scalar(
            $"INSERT INTO conversations(local_day, started_at, ended_at, source_app, status) " +
            $"SELECT min(local_day), min(started_at), max(ended_at), (SELECT source_app FROM conversations WHERE id = $old), 'ended' " +
            $"FROM segments WHERE {Moving} RETURNING id", args);
        Run($"UPDATE segments SET conversation_id = $new WHERE {Moving}", [.. args, ("$new", newId)]);
        Run("UPDATE conversations SET ended_at = (SELECT max(ended_at) FROM segments WHERE conversation_id = $old), " +
            "status = 'ended', error = NULL WHERE id = $old", args);
        Run("DELETE FROM meaning_index WHERE kind = 'heard' AND conversation_id = $old", args);   // pieces are rebuilt per meeting
        tx.Commit();
        return newId;
    }

    public Conversation? GetConversation(long id) => ListWhere("id = $id", ("$id", id)) is [var c, ..] ? c : null;

    public IReadOnlyList<Conversation> ListConversations(DateOnly localDay) =>
        ListWhere("local_day = $day", ("$day", Db.Day(localDay)));

    /// <summary>Conversations from <paramref name="from"/> to <paramref name="to"/> (local days), oldest first.</summary>
    public IReadOnlyList<Conversation> ListConversations(DateOnly from, DateOnly to) =>
        ListWhere("local_day >= $a AND local_day <= $b", ("$a", Db.Day(from)), ("$b", Db.Day(to)));

    /// <summary>
    /// Seconds of transcribed speech per voice per conversation, for meeting insights. A voice merged into another
    /// counts under the one it was merged into; your microphone and your own voice count as "me".
    /// </summary>
    public IReadOnlyList<(long ConversationId, string Speaker, bool IsMe, double Seconds)> TalkTime(DateOnly from, DateOnly to)
    {
        using var cmd = Db.Command(_db,
            "SELECT s.conversation_id, coalesce(m.name, sp.name, ''), " +
            "  max(s.source = 'me' OR coalesce(m.kind, sp.kind, '') = 'me'), " +
            "  sum((julianday(s.ended_at) - julianday(s.started_at)) * 86400.0) " +
            "FROM segments s LEFT JOIN speakers sp ON sp.id = s.speaker_id LEFT JOIN speakers m ON m.id = sp.merged_into " +
            "WHERE s.local_day >= $a AND s.local_day <= $b " +
            "GROUP BY s.conversation_id, coalesce(m.id, sp.id, -1), (s.source = 'me' OR coalesce(m.kind, sp.kind, '') = 'me')", null,
            ("$a", Db.Day(from)), ("$b", Db.Day(to)));
        using var r = cmd.ExecuteReader();
        var rows = new List<(long, string, bool, double)>();
        while (r.Read())
        {
            rows.Add((r.GetInt64(0), r.GetString(1), r.GetInt64(2) != 0, r.IsDBNull(3) ? 0 : Math.Max(0, r.GetDouble(3))));
        }

        return rows;
    }

    /// <summary>Every line of one conversation, in order, with speaker names and ids (the meeting view).</summary>
    public IReadOnlyList<TranscriptLine> Lines(long conversationId)
    {
        using var cmd = Db.Command(_db,
            "SELECT s.id, s.started_at, coalesce(sp.name, ''), s.source, s.text, s.conversation_id, s.speaker_id, " +
            "EXISTS(SELECT 1 FROM highlights h WHERE h.segment_id = s.id) FROM segments s " +
            "LEFT JOIN speakers sp ON sp.id = s.speaker_id WHERE s.conversation_id = $c ORDER BY s.started_at, s.id", null, ("$c", conversationId));
        using var r = cmd.ExecuteReader();
        var lines = new List<TranscriptLine>();
        while (r.Read())
        {
            lines.Add(new TranscriptLine(r.GetInt64(0), Db.ReadTime(r.GetString(1)), r.GetString(2),
                r.GetString(3) == "me" ? AudioSourceKind.Me : AudioSourceKind.Call, r.GetString(4), r.GetInt64(5), r.IsDBNull(6) ? null : r.GetInt64(6), r.GetInt64(7) != 0));
        }

        return lines;
    }

    /// <summary>The conversation a transcript line belongs to (Search results link to their meeting).</summary>
    public long? ConversationOfLine(long segmentId) => ConversationOf("segment", segmentId);

    /// <summary>The discussion points saved with a conversation's notes ("Topic: point"), for the minutes.</summary>
    public IReadOnlyList<string> Points(long conversationId)
    {
        using var cmd = Db.Command(_db, "SELECT points FROM conversations WHERE id = $id", null, ("$id", conversationId));
        return cmd.ExecuteScalar() is string json ? System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? [] : [];
    }

    /// <summary>The conversation a search hit belongs to: kind is "segment", "note" or "todo" (null when it has none).</summary>
    public long? ConversationOf(string kind, long id)
    {
        var table = kind switch { "segment" => "segments", "note" => "notes", "todo" => "todos", _ => null };
        if (table is null)
        {
            return null;
        }

        using var cmd = Db.Command(_db, $"SELECT conversation_id FROM {table} WHERE id = $id", null, ("$id", id));
        return cmd.ExecuteScalar() is long c ? c : null;
    }

    /// <summary>The newest transcript lines with speaker names, oldest first (for the live transcript).</summary>
    public IReadOnlyList<TranscriptLine> LatestLines(int limit)
    {
        using var cmd = Db.Command(_db,
            "SELECT s.id, s.started_at, coalesce(sp.name, ''), s.source, s.text, s.conversation_id, s.speaker_id, " +
            "EXISTS(SELECT 1 FROM highlights h WHERE h.segment_id = s.id) FROM segments s " +
            "LEFT JOIN speakers sp ON sp.id = s.speaker_id ORDER BY s.started_at DESC, s.id DESC LIMIT $n", null, ("$n", limit));
        using var r = cmd.ExecuteReader();
        var lines = new List<TranscriptLine>();
        while (r.Read())
        {
            lines.Add(new TranscriptLine(r.GetInt64(0), Db.ReadTime(r.GetString(1)), r.GetString(2),
                r.GetString(3) == "me" ? AudioSourceKind.Me : AudioSourceKind.Call, r.GetString(4), r.GetInt64(5), r.IsDBNull(6) ? null : r.GetInt64(6), r.GetInt64(7) != 0));
        }

        lines.Reverse();
        return lines;
    }

    /// <summary>The lines said in the half minute before <paramref name="at"/> (what a marked moment refers to).</summary>
    public IReadOnlyList<TranscriptLine> LinesBefore(DateTimeOffset at, TimeSpan window)
    {
        using var cmd = Db.Command(_db,
            "SELECT s.id, s.started_at, coalesce(sp.name, ''), s.source, s.text, s.conversation_id, s.speaker_id, " +
            "EXISTS(SELECT 1 FROM highlights h WHERE h.segment_id = s.id) FROM segments s " +
            "LEFT JOIN speakers sp ON sp.id = s.speaker_id WHERE s.ended_at >= $from AND s.started_at <= $to ORDER BY s.started_at, s.id", null,
            ("$from", Db.Time(at - window)), ("$to", Db.Time(at)));
        using var r = cmd.ExecuteReader();
        var lines = new List<TranscriptLine>();
        while (r.Read())
        {
            lines.Add(new TranscriptLine(r.GetInt64(0), Db.ReadTime(r.GetString(1)), r.GetString(2),
                r.GetString(3) == "me" ? AudioSourceKind.Me : AudioSourceKind.Call, r.GetString(4), r.GetInt64(5), r.IsDBNull(6) ? null : r.GetInt64(6), r.GetInt64(7) != 0));
        }

        return lines;
    }

    /// <summary>Lines like "[10:01:02 Meera (call)] text", in local time, for the note-maker.</summary>
    public string Transcript(long conversationId)
    {
        using var cmd = Db.Command(_db,
            "SELECT s.started_at, s.source, s.text, sp.name FROM segments s LEFT JOIN speakers sp ON sp.id = s.speaker_id " +
            "WHERE s.conversation_id = $id ORDER BY s.started_at, s.id", null, ("$id", conversationId));
        using var r = cmd.ExecuteReader();
        var lines = new List<string>();
        while (r.Read())
        {
            var at = TimeZoneInfo.ConvertTime(Db.ReadTime(r.GetString(0)), _zone).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            var who = r.IsDBNull(3) ? r.GetString(1) : $"{r.GetString(3)} ({r.GetString(1)})";
            lines.Add($"[{at} {who}] {r.GetString(2)}");
        }

        return string.Join('\n', lines);
    }

    /// <summary>Full-text search over transcript lines, notes and to-dos. Every word must match (prefix match).</summary>
    public IReadOnlyList<SearchHit> Search(string query, int limit = 50)
    {
        var fts = FtsQuery(query);
        if (fts.Length == 0)
        {
            return [];
        }

        const string sql = """
            SELECT 'segment', s.id, s.text, s.local_day FROM segments_fts f JOIN segments s ON s.id = f.rowid
              WHERE segments_fts MATCH $q
            UNION ALL
            SELECT 'note', n.id, n.title, n.local_day FROM notes_fts f JOIN notes n ON n.id = f.rowid
              WHERE notes_fts MATCH $q
            UNION ALL
            SELECT 'todo', t.id, t.title, t.local_day FROM todos_fts f JOIN todos t ON t.id = f.rowid
              WHERE todos_fts MATCH $q
            LIMIT $limit
            """;
        using var cmd = Db.Command(_db, sql, null, ("$q", fts), ("$limit", limit));
        using var r = cmd.ExecuteReader();
        var hits = new List<SearchHit>();
        while (r.Read())
        {
            hits.Add(new SearchHit(r.GetString(0), r.GetInt64(1), r.GetString(2), Db.ReadDay(r.GetString(3))));
        }

        return hits;
    }

    private static string FtsQuery(string query) =>
        string.Join(' ', (query ?? "")
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Replace("\"", "", StringComparison.Ordinal))
            .Where(w => w.Length > 0)
            .Select(w => $"\"{w}\"*"));

    /// <summary>Star or unstar a transcript line ("key moment"). Returns true when it is now highlighted.</summary>
    public bool ToggleHighlight(long segmentId)
    {
        using (var del = Db.Command(_db, "DELETE FROM highlights WHERE segment_id = $s", null, ("$s", segmentId)))
        {
            if (del.ExecuteNonQuery() > 0)
            {
                return false;
            }
        }

        using var add = Db.Command(_db, "INSERT INTO highlights(segment_id, created_at) SELECT id, $now FROM segments WHERE id = $s", null,
            ("$s", segmentId), ("$now", Db.Time(DateTimeOffset.UtcNow)));
        return add.ExecuteNonQuery() > 0;
    }

    /// <summary>The highlighted lines of one conversation, or of one day (local days), in the order they were said.</summary>
    public IReadOnlyList<TranscriptLine> Highlights(long? conversationId = null, DateOnly? day = null)
    {
        using var cmd = Db.Command(_db,
            "SELECT s.id, s.started_at, coalesce(sp.name, ''), s.source, s.text, s.conversation_id, s.speaker_id, 1 FROM highlights h " +
            "JOIN segments s ON s.id = h.segment_id LEFT JOIN speakers sp ON sp.id = s.speaker_id " +
            "WHERE ($c IS NULL OR s.conversation_id = $c) AND ($d IS NULL OR s.local_day = $d) ORDER BY s.started_at, s.id", null,
            ("$c", conversationId), ("$d", day is { } d ? Db.Day(d) : null));
        using var r = cmd.ExecuteReader();
        var lines = new List<TranscriptLine>();
        while (r.Read())
        {
            lines.Add(new TranscriptLine(r.GetInt64(0), Db.ReadTime(r.GetString(1)), r.GetString(2),
                r.GetString(3) == "me" ? AudioSourceKind.Me : AudioSourceKind.Call, r.GetString(4), r.GetInt64(5), r.IsDBNull(6) ? null : r.GetInt64(6), true));
        }

        return lines;
    }

    /// <summary>
    /// Conversations with one person, newest first: their voice was heard (<paramref name="speakerId"/>, with voices
    /// merged into them), or the notes named them among the people there.
    /// </summary>
    public IReadOnlyList<Conversation> ConversationsWith(long? speakerId, string name, int limit = 30)
    {
        var quoted = "%" + Db.Json(new[] { name.Trim() }).Trim('[', ']') + "%";      // "Priya" as stored in the people JSON
        var list = ListWhere(
            "(id IN (SELECT conversation_id FROM segments WHERE speaker_id = $s OR speaker_id IN (SELECT id FROM speakers WHERE merged_into = $s)) " +
            "OR people LIKE $p COLLATE NOCASE)",
            ("$s", speakerId ?? -1), ("$p", quoted));
        list.Reverse();
        return list.Count > limit ? list[..limit] : list;
    }

    private List<Conversation> ListWhere(string where, params (string Name, object? Value)[] args)
    {
        using var cmd = Db.Command(_db,
            "SELECT id, local_day, started_at, ended_at, status, title, summary, project, category, source_app, error " +
            $"FROM conversations WHERE {where} ORDER BY started_at", null, args);
        using var r = cmd.ExecuteReader();
        var list = new List<Conversation>();
        while (r.Read())
        {
            list.Add(new Conversation(
                r.GetInt64(0), Db.ReadDay(r.GetString(1)), Db.ReadTime(r.GetString(2)), Db.ReadTime(r.GetString(3)),
                Enum.Parse<ConversationStatus>(r.GetString(4), ignoreCase: true),
                r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6),
                r.IsDBNull(7) ? null : r.GetString(7),
                r.IsDBNull(8) ? null : ParseCategory(r.GetString(8)),
                r.IsDBNull(9) ? null : r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10)));
        }

        return list;
    }

    private DateOnly LocalDay(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, _zone).DateTime);

    private static string SourceText(AudioSourceKind source) => source == AudioSourceKind.Me ? "me" : "call";

    private static ConversationCategory ParseCategory(string value) =>
        value == "small_talk" ? ConversationCategory.SmallTalk : Enum.Parse<ConversationCategory>(value, ignoreCase: true);
}
