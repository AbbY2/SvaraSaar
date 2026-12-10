using Microsoft.Data.Sqlite;

namespace SvaraSaar.Data;

public sealed record LoggedEvent(long Id, DateTimeOffset At, string Kind, string? Detail);

/// <summary>
/// The events table: meetings started and ended, consent given or declined, moments marked, exports and
/// deletions. A plain audit trail the user can export; it holds no transcript text.
/// </summary>
public sealed class EventLog(SqliteConnection db, bool ownsConnection = false) : IDisposable
{
    private readonly Lock _gate = new();

    public void Dispose()
    {
        if (ownsConnection)
        {
            db.Dispose();
        }
    }

    public void Log(string kind, string? detail = null)
    {
        lock (_gate)
        {
            using var cmd = Db.Command(db, "INSERT INTO events(at, kind, detail) VALUES ($at, $k, $d)", null,
                ("$at", Db.Time(DateTimeOffset.UtcNow)), ("$k", kind), ("$d", detail));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Newest first; optionally only one kind and only since a time.</summary>
    public IReadOnlyList<LoggedEvent> Recent(int limit = 100, string? kind = null, DateTimeOffset? since = null)
    {
        lock (_gate)
        {
            using var cmd = Db.Command(db,
                "SELECT id, at, kind, detail FROM events WHERE ($k IS NULL OR kind = $k) AND ($s IS NULL OR at >= $s) ORDER BY at DESC, id DESC LIMIT $n",
                null, ("$k", kind), ("$s", since is { } s ? Db.Time(s) : null), ("$n", limit));
            using var r = cmd.ExecuteReader();
            var list = new List<LoggedEvent>();
            while (r.Read())
            {
                list.Add(new LoggedEvent(r.GetInt64(0), Db.ReadTime(r.GetString(1)), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3)));
            }

            return list;
        }
    }
}
