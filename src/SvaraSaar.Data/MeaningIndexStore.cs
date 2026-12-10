using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

namespace SvaraSaar.Data;

/// <summary>One indexed piece: transcript lines <see cref="RefId"/>..<see cref="LastRefId"/>, or a note / to-do.</summary>
public sealed record MeaningEntry(string Kind, long RefId, long LastRefId, long? ConversationId, DateOnly Day, string ContentHash);

public sealed record MeaningHit(MeaningEntry Entry, float Score);

/// <summary>A piece waiting to be (re)indexed: its text is used once to make the vector, then dropped.</summary>
public sealed record MeaningPiece(string Kind, long RefId, long LastRefId, long? ConversationId, DateOnly Day, string Text, string ContentHash);

/// <summary>
/// The meaning-search vectors (in the encrypted database). Search is a straight comparison with every vector in
/// the date range: thousands of pieces take milliseconds, and nothing has to be kept in memory.
/// </summary>
public sealed class MeaningIndexStore(SqliteConnection db)
{
    public void Upsert(MeaningPiece piece, string model, float[] vector)
    {
        ArgumentNullException.ThrowIfNull(piece);
        ArgumentNullException.ThrowIfNull(vector);
        using var cmd = Db.Command(db,
            "INSERT INTO meaning_index(kind, ref_id, last_ref_id, conversation_id, local_day, model, content_hash, vector) VALUES ($k, $r, $l, $c, $d, $m, $h, $v) " +
            "ON CONFLICT(kind, ref_id) DO UPDATE SET last_ref_id = $l, conversation_id = $c, local_day = $d, model = $m, content_hash = $h, vector = $v", null,
            ("$k", piece.Kind), ("$r", piece.RefId), ("$l", piece.LastRefId), ("$c", piece.ConversationId), ("$d", Db.Day(piece.Day)),
            ("$m", model), ("$h", piece.ContentHash), ("$v", MemoryMarshal.AsBytes(vector.AsSpan()).ToArray()));
        cmd.ExecuteNonQuery();
    }

    /// <summary>What is indexed now, by (kind, ref id): its content hash and model, to skip unchanged pieces.</summary>
    public Dictionary<(string Kind, long RefId), (string Hash, string Model, long LastRefId)> Known()
    {
        using var cmd = Db.Command(db, "SELECT kind, ref_id, content_hash, model, last_ref_id FROM meaning_index", null);
        using var r = cmd.ExecuteReader();
        var known = new Dictionary<(string, long), (string, string, long)>();
        while (r.Read())
        {
            known[(r.GetString(0), r.GetInt64(1))] = (r.GetString(2), r.GetString(3), r.GetInt64(4));
        }

        return known;
    }

    public void Delete(string kind, long refId)
    {
        using var cmd = Db.Command(db, "DELETE FROM meaning_index WHERE kind = $k AND ref_id = $r", null, ("$k", kind), ("$r", refId));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Remove vectors whose transcript lines, notes or to-dos are gone (retention, delete, merge).</summary>
    public int RemoveOrphans()
    {
        using var cmd = Db.Command(db, """
            DELETE FROM meaning_index WHERE
              (kind = 'heard' AND (ref_id NOT IN (SELECT id FROM segments) OR last_ref_id NOT IN (SELECT id FROM segments)))
              OR (kind = 'note' AND ref_id NOT IN (SELECT id FROM notes))
              OR (kind = 'todo' AND ref_id NOT IN (SELECT id FROM todos))
            """, null);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Pieces that are new or changed for <paramref name="model"/>: transcript pieces of conversations quiet since
    /// <paramref name="settledBefore"/>, and every note and to-do. Unchanged pieces are left out; a conversation
    /// whose pieces moved (new lines) has its old pieces removed first.
    /// </summary>
    public IReadOnlyList<MeaningPiece> Pending(string model, DateTimeOffset settledBefore, int maxLines = 6, int maxWords = 60)
    {
        var known = Known();
        var pieces = new List<MeaningPiece>();
        bool Fresh(MeaningPiece p) => !(known.TryGetValue((p.Kind, p.RefId), out var k) && k.Hash == p.ContentHash && k.Model == model && k.LastRefId == p.LastRefId);

        // Conversations whose newest line is not covered yet (or covered by another model).
        var conversations = new List<long>();
        using (var cmd = Db.Command(db, """
            SELECT s.conversation_id FROM segments s GROUP BY s.conversation_id
            HAVING max(s.ended_at) < $settled AND (
              max(s.id) > coalesce((SELECT max(m.last_ref_id) FROM meaning_index m WHERE m.kind = 'heard' AND m.conversation_id = s.conversation_id), 0)
              OR EXISTS (SELECT 1 FROM meaning_index m WHERE m.kind = 'heard' AND m.conversation_id = s.conversation_id AND m.model <> $m))
            """, null, ("$settled", Db.Time(settledBefore)), ("$m", model)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                conversations.Add(r.GetInt64(0));
            }
        }

        foreach (var conversation in conversations)
        {
            var lines = new List<(long Id, string Text, DateOnly Day)>();
            using (var cmd = Db.Command(db, "SELECT id, text, local_day FROM segments WHERE conversation_id = $c ORDER BY started_at, id", null, ("$c", conversation)))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    lines.Add((r.GetInt64(0), r.GetString(1), Db.ReadDay(r.GetString(2))));
                }
            }

            var chunks = Chunk([.. lines.Select(l => (l.Id, l.Text))], maxLines, maxWords);
            var starts = chunks.Select(c => c.FirstId).ToHashSet();
            using (var cmd = Db.Command(db, "SELECT ref_id FROM meaning_index WHERE kind = 'heard' AND conversation_id = $c", null, ("$c", conversation)))
            using (var r = cmd.ExecuteReader())
            {
                var stale = new List<long>();
                while (r.Read())
                {
                    if (!starts.Contains(r.GetInt64(0)))
                    {
                        stale.Add(r.GetInt64(0));
                    }
                }

                r.Close();
                foreach (var s in stale)
                {
                    Delete("heard", s);
                }
            }

            var day = lines.Count > 0 ? lines[0].Day : DateOnly.MinValue;
            pieces.AddRange(chunks.Select(c => new MeaningPiece("heard", c.FirstId, c.LastId, conversation, day, c.Text, Hash(c.Text))).Where(Fresh));
        }

        foreach (var (kind, sql) in new[]
        {
            ("note", "SELECT id, title || '. ' || body, local_day, conversation_id FROM notes"),
            ("todo", "SELECT id, title || CASE WHEN detail <> '' THEN '. ' || detail ELSE '' END || ' (owner: ' || owner || ')', local_day, conversation_id FROM todos"),
        })
        {
            using var cmd = Db.Command(db, sql, null);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var text = r.GetString(1);
                var piece = new MeaningPiece(kind, r.GetInt64(0), r.GetInt64(0), r.IsDBNull(3) ? null : r.GetInt64(3), Db.ReadDay(r.GetString(2)), text, Hash(text));
                if (Fresh(piece))
                {
                    pieces.Add(piece);
                }
            }
        }

        return pieces;
    }

    /// <summary>Consecutive lines grouped into pieces of at most <paramref name="maxLines"/> lines and about <paramref name="maxWords"/> words.</summary>
    public static IReadOnlyList<(long FirstId, long LastId, string Text)> Chunk(IReadOnlyList<(long Id, string Text)> lines, int maxLines = 6, int maxWords = 60)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var chunks = new List<(long, long, string)>();
        var current = new List<(long Id, string Text)>();
        var words = 0;
        foreach (var line in lines)
        {
            var w = line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            if (current.Count > 0 && (current.Count >= maxLines || words + w > maxWords))
            {
                chunks.Add((current[0].Id, current[^1].Id, string.Join(' ', current.Select(c => c.Text.Trim()))));
                current.Clear();
                words = 0;
            }

            current.Add(line);
            words += w;
        }

        if (current.Count > 0)
        {
            chunks.Add((current[0].Id, current[^1].Id, string.Join(' ', current.Select(c => c.Text.Trim()))));
        }

        return chunks;
    }

    private static string Hash(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16];

    public int Count(string model)
    {
        using var cmd = Db.Command(db, "SELECT count(*) FROM meaning_index WHERE model = $m", null, ("$m", model));
        return Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The <paramref name="limit"/> pieces closest in meaning to <paramref name="query"/>, best first.</summary>
    public IReadOnlyList<MeaningHit> Search(float[] query, string model, DateOnly from, DateOnly to, int limit)
    {
        ArgumentNullException.ThrowIfNull(query);
        using var cmd = Db.Command(db,
            "SELECT kind, ref_id, last_ref_id, conversation_id, local_day, content_hash, vector FROM meaning_index " +
            "WHERE model = $m AND local_day >= $a AND local_day <= $b", null, ("$m", model), ("$a", Db.Day(from)), ("$b", Db.Day(to)));
        using var r = cmd.ExecuteReader();
        var best = new PriorityQueue<MeaningHit, float>();
        while (r.Read())
        {
            var bytes = (byte[])r.GetValue(6);
            var vector = MemoryMarshal.Cast<byte, float>(bytes.AsSpan());
            float score = 0;
            for (var j = 0; j < vector.Length && j < query.Length; j++)
            {
                score += vector[j] * query[j];
            }

            var hit = new MeaningHit(new MeaningEntry(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.IsDBNull(3) ? null : r.GetInt64(3),
                Db.ReadDay(r.GetString(4)), r.GetString(5)), score);
            best.Enqueue(hit, score);
            if (best.Count > limit)
            {
                best.Dequeue();   // drop the weakest
            }
        }

        var list = new List<MeaningHit>(best.Count);
        while (best.Count > 0)
        {
            list.Add(best.Dequeue());
        }

        list.Reverse();
        return list;
    }
}
