using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace SvaraSaar.Data;

/// <summary>One audited change: who/what changed (table and row), how, and the values before and after.</summary>
public sealed record AuditEntry(long Id, DateTimeOffset At, string Table, long? RowId, string Action, string? OldJson, string? NewJson, string? Hash);

public sealed record ComplianceStatus(bool Enabled, DateTimeOffset? ChangedAt, long Records, long Unsealed, string? HeadHash, DateTimeOffset? LastSealedAt);

/// <summary>Result of a check: the hash chain, and every audited row compared with its last recorded version.</summary>
public sealed record ComplianceCheck(bool ChainIntact, long Checked, long? BrokenAt, IReadOnlyList<string> ChangedOutside, string? HeadHash)
{
    public bool Ok => ChainIntact && ChangedOutside.Count == 0;
}

/// <summary>
/// Compliance mode for regulated teams. When on, database triggers write an audit row for every insert, edit
/// and delete of transcript lines, notes, to-dos and topic sections (from the app, the MCP server, retention:
/// anything), and refuse changes to the original transcript. This class seals those rows into a SHA-256 hash
/// chain (each record's hash covers the previous one), and checks it: a changed or removed record breaks the
/// chain, and a transcript line, note or to-do changed behind the triggers' back no longer matches its last
/// audited version. Keep the head hash somewhere else (print it, mail it) to prove later that nothing changed.
/// </summary>
public sealed class ComplianceLedger(SqliteConnection db)
{
    public const string Genesis = "SvaraSaar compliance ledger v1";

    public bool Enabled
    {
        get
        {
            using var cmd = Db.Command(db, "SELECT enabled FROM compliance WHERE id = 1", null);
            return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture) == 1;
        }
    }

    /// <summary>Turn compliance mode on or off (the trigger on this table records the change either way), then seal.</summary>
    public void SetEnabled(bool on)
    {
        using (var cmd = Db.Command(db, "UPDATE compliance SET enabled = $e, changed_at = $t WHERE id = 1 AND enabled <> $e", null,
                   ("$e", on ? 1 : 0), ("$t", Db.Time(DateTimeOffset.UtcNow))))
        {
            cmd.ExecuteNonQuery();
        }

        Seal();
    }

    public ComplianceStatus Status()
    {
        using var cmd = Db.Command(db, """
            SELECT c.enabled, c.changed_at,
                   (SELECT count(*) FROM audit_log), (SELECT count(*) FROM audit_log WHERE hash IS NULL),
                   (SELECT hash FROM audit_log WHERE hash IS NOT NULL ORDER BY id DESC LIMIT 1),
                   (SELECT at FROM audit_log WHERE hash IS NOT NULL ORDER BY id DESC LIMIT 1)
            FROM compliance c WHERE c.id = 1
            """, null);
        using var r = cmd.ExecuteReader();
        r.Read();
        return new ComplianceStatus(r.GetInt64(0) == 1, r.IsDBNull(1) ? null : Db.ReadTime(r.GetString(1)), r.GetInt64(2), r.GetInt64(3),
            r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : DateTimeOffset.Parse(r.GetString(5), CultureInfo.InvariantCulture));
    }

    /// <summary>Hash every unsealed record onto the chain, oldest first. Returns how many were sealed.</summary>
    public int Seal()
    {
        using var tx = db.BeginTransaction();
        string prev;
        using (var head = Db.Command(db, "SELECT hash FROM audit_log WHERE hash IS NOT NULL ORDER BY id DESC LIMIT 1", tx))
        {
            prev = head.ExecuteScalar() as string ?? Hash(Genesis);
        }

        var pending = Read("SELECT id, at, table_name, row_id, action, old_json, new_json, hash FROM audit_log WHERE hash IS NULL ORDER BY id", tx);
        foreach (var e in pending)
        {
            var hash = Hash(Canonical(prev, e));
            using var update = Db.Command(db, "UPDATE audit_log SET prev_hash = $p, hash = $h WHERE id = $id AND hash IS NULL", tx,
                ("$p", prev), ("$h", hash), ("$id", e.Id));
            update.ExecuteNonQuery();
            prev = hash;
        }

        tx.Commit();
        return pending.Count;
    }

    /// <summary>Re-compute the whole chain and compare every audited row with its last recorded version.</summary>
    public ComplianceCheck Verify()
    {
        var prev = Hash(Genesis);
        long count = 0;
        long? broken = null;
        string? head = null;
        foreach (var e in Read("SELECT id, at, table_name, row_id, action, old_json, new_json, hash FROM audit_log WHERE hash IS NOT NULL ORDER BY id", null))
        {
            count++;
            var expected = Hash(Canonical(prev, e));
            if (!string.Equals(expected, e.Hash, StringComparison.Ordinal))
            {
                broken ??= e.Id;
            }

            prev = e.Hash ?? expected;
            head = e.Hash;
        }

        // A row whose current values differ from its newest audit record was changed with the triggers bypassed;
        // a row with no audit record at all, created while compliance was on, was added the same way.
        var changed = new List<string>();
        foreach (var (table, _, _) in Schema.Audited)
        {
            using var cmd = Db.Command(db, $"""
                SELECT t.id FROM {table} t
                JOIN audit_log a ON a.id = (SELECT max(id) FROM audit_log WHERE table_name = '{table}' AND row_id = t.id)
                WHERE a.action <> 'delete' AND a.new_json IS NOT {Schema.RowJson(table, "t.")}
                """, null);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                changed.Add($"{table} #{r.GetInt64(0)}");
            }
        }

        return new ComplianceCheck(broken is null, count, broken, changed, head);
    }

    public IReadOnlyList<AuditEntry> Recent(int limit = 200) =>
        Read("SELECT id, at, table_name, row_id, action, old_json, new_json, hash FROM audit_log ORDER BY id DESC LIMIT $n", null, ("$n", limit));

    /// <summary>The audit trail as JSON lines plus a verification summary, for an auditor. Returns the file written.</summary>
    public string Export(string folder)
    {
        Seal();
        var check = Verify();
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"svarasaar-audit-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl");
        using var w = new StreamWriter(path, false, new UTF8Encoding(false));
        w.WriteLine(JsonSerializer.Serialize(new
        {
            kind = "summary",
            exported_at = DateTimeOffset.UtcNow,
            genesis = Genesis,
            algorithm = "sha256(prev_hash|id|at|table|row_id|action|old_json|new_json)",
            records = check.Checked,
            chain_intact = check.ChainIntact,
            broken_at = check.BrokenAt,
            changed_outside = check.ChangedOutside,
            head_hash = check.HeadHash,
        }));
        foreach (var e in Read("SELECT id, at, table_name, row_id, action, old_json, new_json, hash FROM audit_log ORDER BY id", null))
        {
            w.WriteLine(JsonSerializer.Serialize(new { e.Id, e.At, table = e.Table, row_id = e.RowId, action = e.Action, old = e.OldJson, @new = e.NewJson, hash = e.Hash }));
        }

        return path;
    }

    /// <summary>The exact text each record's hash covers.</summary>
    public static string Canonical(string prevHash, AuditEntry e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return string.Join('|', prevHash, e.Id.ToString(CultureInfo.InvariantCulture), e.At.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            e.Table, e.RowId?.ToString(CultureInfo.InvariantCulture) ?? "", e.Action, e.OldJson ?? "", e.NewJson ?? "");
    }

    public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private List<AuditEntry> Read(string sql, SqliteTransaction? tx, params (string, object?)[] args)
    {
        using var cmd = Db.Command(db, sql, tx, args);
        using var r = cmd.ExecuteReader();
        var list = new List<AuditEntry>();
        while (r.Read())
        {
            list.Add(new AuditEntry(r.GetInt64(0), DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
                r.GetString(2), r.IsDBNull(3) ? null : r.GetInt64(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7)));
        }

        return list;
    }
}
