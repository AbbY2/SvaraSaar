using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Core.Speakers;

namespace SvaraSaar.Data;

/// <summary>One person on the People page.</summary>
public sealed record Person(long Id, string Name, SpeakerKind Kind, double Seconds, int Conversations, DateTimeOffset? LastHeard, IReadOnlyList<string> RecentLines);

/// <summary>
/// Voices heard, their fingerprints (never leave the PC; encrypted with the database) and names.
/// New voices get placeholder names "Voice 1", "Voice 2" ... that cannot be confused with real people, so
/// renaming a placeholder can safely rewrite it in notes and to-dos. (PA used real first names as
/// placeholders and rewrote them everywhere, which also changed mentions of real colleagues.)
/// Transcript lines store the speaker id, so names in transcripts always follow renames and merges.
/// </summary>
public sealed partial class SpeakerStore(SqliteConnection db)
{
    private static readonly (string Table, string[] Columns)[] TextColumns =
    [
        ("todos", ["title", "detail", "owner"]),
        ("notes", ["title", "body"]),
        ("conversations", ["title", "summary", "people", "points"]),
        ("topics", ["title", "summary"]),
        ("topic_updates", ["summary", "points", "people"]),
    ];

    private readonly Lock _gate = new();

    public IReadOnlyList<VoiceProfile> Voices()
    {
        using var cmd = Db.Command(db, "SELECT id, centroid, samples FROM speakers WHERE merged_into IS NULL AND centroid IS NOT NULL", null);
        using var r = cmd.ExecuteReader();
        var list = new List<VoiceProfile>();
        while (r.Read())
        {
            list.Add(new VoiceProfile(r.GetInt64(0), MemoryMarshal.Cast<byte, float>((byte[])r.GetValue(1)).ToArray(), r.GetInt32(2)));
        }

        return list;
    }

    /// <summary>Match a fingerprint to a person (creating one when it is a new, clear voice). Returns id and score.</summary>
    public (long? SpeakerId, double Score) Identify(float[] fingerprint, double seconds, long? previousId, SpeakerSettings settings)
    {
        lock (_gate)
        {
            var fp = SpeakerMatcher.Normalize(fingerprint);
            var voices = Voices();
            var decision = SpeakerMatcher.Decide(voices, fp, seconds, previousId, settings);
            var now = Db.Time(DateTimeOffset.UtcNow);
            if (decision.CreateNew)
            {
                return (Create(fp, seconds), 1.0);
            }

            if (decision.SpeakerId is not { } id)
            {
                return (null, decision.Score);
            }

            if (decision.RefineCentroid && voices.FirstOrDefault(v => v.Id == id) is { } voice)
            {
                using var refine = Db.Command(db,
                    "UPDATE speakers SET centroid = $c, samples = samples + 1, seconds = seconds + $s, last_heard = $now WHERE id = $id", null,
                    ("$c", Blob(SpeakerMatcher.Refine(voice.Centroid, voice.Samples, fp))), ("$s", seconds), ("$now", now), ("$id", id));
                refine.ExecuteNonQuery();
            }
            else
            {
                using var heard = Db.Command(db, "UPDATE speakers SET seconds = seconds + $s, last_heard = $now WHERE id = $id", null,
                    ("$s", seconds), ("$now", now), ("$id", id));
                heard.ExecuteNonQuery();
            }

            return (id, decision.Score);
        }
    }

    public long Create(float[]? centroid, double seconds, string? name = null, SpeakerKind kind = SpeakerKind.Auto)
    {
        var now = Db.Time(DateTimeOffset.UtcNow);
        using var cmd = Db.Command(db,
            "INSERT INTO speakers(name, kind, centroid, samples, seconds, created_at, last_heard) VALUES ($n, $k, $c, $samples, $s, $now, $now) RETURNING id",
            null, ("$n", name ?? NextPlaceholder()), ("$k", EnumNames.ToText(kind)), ("$c", centroid is null ? null : Blob(centroid)),
            ("$samples", centroid is null ? 0 : 1), ("$s", seconds), ("$now", now));
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public Speaker? Get(long id)
    {
        using var cmd = Db.Command(db, "SELECT id, name, kind, samples, seconds, merged_into, last_heard FROM speakers WHERE id = $id", null, ("$id", id));
        using var r = cmd.ExecuteReader();
        return r.Read()
            ? new Speaker(r.GetInt64(0), r.GetString(1), EnumNames.Parse<SpeakerKind>(r.GetString(2)) ?? SpeakerKind.Auto, r.GetInt32(3), r.GetDouble(4),
                r.IsDBNull(5) ? null : r.GetInt64(5), r.IsDBNull(6) ? null : Db.ReadTime(r.GetString(6)))
            : null;
    }

    /// <summary>Everyone heard, you first, then by talk time, with a few recent lines each.</summary>
    public IReadOnlyList<Person> People(int recentLines = 3)
    {
        var people = new List<Person>();
        using (var cmd = Db.Command(db,
            "SELECT s.id, s.name, s.kind, s.seconds, s.last_heard, (SELECT count(DISTINCT conversation_id) FROM segments WHERE speaker_id = s.id) " +
            "FROM speakers s WHERE s.merged_into IS NULL ORDER BY (s.kind = 'me') DESC, s.seconds DESC", null))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                people.Add(new Person(r.GetInt64(0), r.GetString(1), EnumNames.Parse<SpeakerKind>(r.GetString(2)) ?? SpeakerKind.Auto, r.GetDouble(3),
                    r.GetInt32(5), r.IsDBNull(4) ? null : Db.ReadTime(r.GetString(4)), []));
            }
        }

        return [.. people.Select(p => p with { RecentLines = Lines(p.Id, recentLines) })];
    }

    /// <summary>
    /// Give a voice a name. Transcripts follow at once (they store the id). When the old name was a
    /// "Voice N" placeholder it is also replaced in notes, to-dos, topics and summaries.
    /// </summary>
    public Speaker Rename(long id, string name, SpeakerKind kind = SpeakerKind.Named)
    {
        var clean = string.Join(' ', (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length is 0 or > 60)
        {
            throw new ArgumentException("A name needs 1 to 60 characters.", nameof(name));
        }

        var old = Get(id) ?? throw new KeyNotFoundException($"speaker {id} not found");
        using var tx = db.BeginTransaction();
        if (kind == SpeakerKind.Me)
        {
            using var others = Db.Command(db, "UPDATE speakers SET kind = 'named' WHERE kind = 'me' AND id <> $id", tx, ("$id", id));
            others.ExecuteNonQuery();
        }

        using (var cmd = Db.Command(db, "UPDATE speakers SET name = $n, kind = $k WHERE id = $id", tx,
            ("$n", clean), ("$k", EnumNames.ToText(kind)), ("$id", id)))
        {
            cmd.ExecuteNonQuery();
        }

        if (IsPlaceholder(old.Name))
        {
            ReplaceEverywhere(old.Name, clean, tx);
        }

        tx.Commit();
        return Get(id)!;
    }

    /// <summary>The person who already has this name (other than <paramref name="id"/>), or null: naming the voice joins them.</summary>
    public Person? SameName(long id, string name)
    {
        var clean = string.Join(' ', (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return clean.Length == 0 ? null : People(0).FirstOrDefault(p => p.Id != id && p.Name.Equals(clean, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// "Name this voice" on a transcript line. When someone already has the name, the voice is the same person heard
    /// again: it is merged into them (their lines, fingerprint and talk time join), so there are never two "Priya"s.
    /// Otherwise the voice is renamed. Your own name (<paramref name="myName"/>) marks the voice as you.
    /// </summary>
    public (Speaker Speaker, bool Merged) NameVoice(long id, string name, string myName)
    {
        if (SameName(id, name) is { } existing)
        {
            return (Merge(id, existing.Id), true);
        }

        var isMe = myName.Length > 0 && !myName.Equals("me", StringComparison.OrdinalIgnoreCase) &&
                   string.Join(' ', (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)).Equals(myName.Trim(), StringComparison.OrdinalIgnoreCase);
        return (Rename(id, name ?? "", isMe ? SpeakerKind.Me : SpeakerKind.Named), false);
    }

    /// <summary>The same person was heard as two voices: move everything from <paramref name="sourceId"/> to <paramref name="targetId"/>.</summary>
    public Speaker Merge(long sourceId, long targetId)
    {
        if (sourceId == targetId)
        {
            throw new ArgumentException("Cannot merge a person into themselves.", nameof(targetId));
        }

        var src = Get(sourceId) ?? throw new KeyNotFoundException($"speaker {sourceId} not found");
        var dst = Get(targetId) ?? throw new KeyNotFoundException($"speaker {targetId} not found");
        var voices = Voices().ToDictionary(v => v.Id);
        float[]? centroid = (voices.GetValueOrDefault(sourceId), voices.GetValueOrDefault(targetId)) switch
        {
            ({ } a, { } b) => SpeakerMatcher.Normalize([.. a.Centroid.Zip(b.Centroid, (x, y) => (x * Math.Max(a.Samples, 1)) + (y * Math.Max(b.Samples, 1)))]),
            ({ } a, null) => a.Centroid,
            (null, { } b) => b.Centroid,
            _ => null,
        };

        using var tx = db.BeginTransaction();
        using (var seg = Db.Command(db, "UPDATE segments SET speaker_id = $t WHERE speaker_id = $s", tx, ("$t", targetId), ("$s", sourceId)))
        {
            seg.ExecuteNonQuery();
        }

        using (var upd = Db.Command(db,
            "UPDATE speakers SET centroid = coalesce($c, centroid), samples = samples + $samples, seconds = seconds + $secs WHERE id = $t", tx,
            ("$c", centroid is null ? null : Blob(centroid)), ("$samples", src.Samples), ("$secs", src.Seconds), ("$t", targetId)))
        {
            upd.ExecuteNonQuery();
        }

        using (var mark = Db.Command(db, "UPDATE speakers SET merged_into = $t WHERE id = $s", tx, ("$t", targetId), ("$s", sourceId)))
        {
            mark.ExecuteNonQuery();
        }

        if (IsPlaceholder(src.Name))
        {
            ReplaceEverywhere(src.Name, dst.Name, tx);
        }

        tx.Commit();
        return Get(targetId)!;
    }

    /// <summary>
    /// Forget a person: their voice fingerprint and name are deleted (with any voices merged into them) and their
    /// transcript lines no longer say who spoke. The words stay, as they are part of your own meeting record.
    /// A later recording of the same person starts as a new "Voice N".
    /// </summary>
    public void Forget(long id)
    {
        using var tx = db.BeginTransaction();
        var ids = new List<long> { id };
        using (var merged = Db.Command(db, "SELECT id FROM speakers WHERE merged_into = $id", tx, ("$id", id)))
        using (var r = merged.ExecuteReader())
        {
            while (r.Read())
            {
                ids.Add(r.GetInt64(0));
            }
        }

        foreach (var sid in ids)
        {
            using var unlink = Db.Command(db, "UPDATE segments SET speaker_id = NULL, speaker_score = NULL WHERE speaker_id = $id", tx, ("$id", sid));
            unlink.ExecuteNonQuery();
        }

        foreach (var sid in ids.AsEnumerable().Reverse())
        {
            using var delete = Db.Command(db, "DELETE FROM speakers WHERE id = $id", tx, ("$id", sid));
            delete.ExecuteNonQuery();
        }

        tx.Commit();
    }

    /// <summary>
    /// When nobody is marked as you yet: the voice that dominates your microphone (at least 60% of at least
    /// two minutes of mic speech) becomes you.
    /// </summary>
    public long? MaybeEnrollMe(string myName, double minMicSeconds = 120)
    {
        using (var exists = Db.Command(db, "SELECT 1 FROM speakers WHERE kind = 'me' AND merged_into IS NULL", null))
        {
            if (exists.ExecuteScalar() is not null)
            {
                return null;
            }
        }

        var totals = new List<(long Id, double Seconds)>();
        using (var cmd = Db.Command(db,
            "SELECT speaker_id, sum((julianday(ended_at) - julianday(started_at)) * 86400) FROM segments " +
            "WHERE source = 'me' AND speaker_id IS NOT NULL GROUP BY speaker_id ORDER BY 2 DESC", null))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                totals.Add((r.GetInt64(0), r.IsDBNull(1) ? 0 : r.GetDouble(1)));
            }
        }

        var all = totals.Sum(t => t.Seconds);
        if (totals.Count == 0 || all < minMicSeconds || totals[0].Seconds < 0.6 * all || Get(totals[0].Id) is not { Kind: SpeakerKind.Auto, MergedInto: null })
        {
            return null;
        }

        Rename(totals[0].Id, string.IsNullOrWhiteSpace(myName) ? "Me" : myName, SpeakerKind.Me);
        return totals[0].Id;
    }

    public static bool IsPlaceholder(string name) => PlaceholderName().IsMatch(name ?? "");

    private string NextPlaceholder()
    {
        using var cmd = Db.Command(db, "SELECT name FROM speakers", null);
        using var r = cmd.ExecuteReader();
        var max = 0;
        while (r.Read())
        {
            var m = PlaceholderName().Match(r.GetString(0));
            if (m.Success)
            {
                max = Math.Max(max, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            }
        }

        return string.Create(CultureInfo.InvariantCulture, $"Voice {max + 1}");
    }

    private void ReplaceEverywhere(string placeholder, string name, SqliteTransaction tx)
    {
        // "Voice 1" must not match inside "Voice 12".
        var rx = new Regex($@"(?<![\w]){Regex.Escape(placeholder)}(?![\w])", RegexOptions.CultureInvariant);
        foreach (var (table, columns) in TextColumns)
        {
            foreach (var column in columns)
            {
                var changes = new List<(long Id, string Text)>();
                using (var read = Db.Command(db, $"SELECT id, {column} FROM {table} WHERE {column} LIKE $like", tx, ("$like", $"%{placeholder}%")))
                using (var r = read.ExecuteReader())
                {
                    while (r.Read())
                    {
                        var text = r.GetString(1);
                        if (rx.IsMatch(text))
                        {
                            // JSON columns hold names inside strings; the replacement keeps them valid.
                            changes.Add((r.GetInt64(0), rx.Replace(text, name.Replace("\"", "'", StringComparison.Ordinal))));
                        }
                    }
                }

                foreach (var (rowId, text) in changes)
                {
                    using var write = Db.Command(db, $"UPDATE {table} SET {column} = $v WHERE id = $id", tx, ("$v", text), ("$id", rowId));
                    write.ExecuteNonQuery();
                }
            }
        }
    }

    private List<string> Lines(long speakerId, int limit)
    {
        using var cmd = Db.Command(db, "SELECT text FROM segments WHERE speaker_id = $id ORDER BY started_at DESC LIMIT $n", null, ("$id", speakerId), ("$n", limit));
        using var r = cmd.ExecuteReader();
        var lines = new List<string>();
        while (r.Read())
        {
            lines.Add(r.GetString(0));
        }

        return lines;
    }

    private static byte[] Blob(float[] v) => MemoryMarshal.AsBytes(v.AsSpan()).ToArray();

    [GeneratedRegex(@"^Voice (\d+)$")]
    private static partial Regex PlaceholderName();
}
