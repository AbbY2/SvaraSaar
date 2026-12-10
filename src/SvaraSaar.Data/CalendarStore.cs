using Microsoft.Data.Sqlite;

namespace SvaraSaar.Data;

/// <summary>A meeting from the user's calendar, as stored.</summary>
public sealed record Meeting(string Uid, DateTimeOffset Start, DateTimeOffset End, string Title, IReadOnlyList<string> Attendees, string? Organizer, string? Location);

/// <summary>The synced calendar window (kept in the encrypted database, replaced on every sync).</summary>
public sealed class CalendarStore(SqliteConnection db)
{
    /// <summary>Replace everything between <paramref name="from"/> and <paramref name="to"/> with a fresh sync.</summary>
    public void Replace(DateTimeOffset from, DateTimeOffset to, IEnumerable<Meeting> meetings)
    {
        ArgumentNullException.ThrowIfNull(meetings);
        using var tx = db.BeginTransaction();
        using (var clear = Db.Command(db, "DELETE FROM calendar_events WHERE ends_at > $f AND starts_at < $t", tx, ("$f", Db.Time(from)), ("$t", Db.Time(to))))
        {
            clear.ExecuteNonQuery();
        }

        foreach (var m in meetings)
        {
            using var add = Db.Command(db,
                "INSERT INTO calendar_events(uid, starts_at, ends_at, title, attendees, organizer, location) VALUES ($u, $s, $e, $t, $a, $o, $l)", tx,
                ("$u", m.Uid), ("$s", Db.Time(m.Start)), ("$e", Db.Time(m.End)), ("$t", m.Title), ("$a", Db.Json(m.Attendees)), ("$o", m.Organizer), ("$l", m.Location));
            add.ExecuteNonQuery();
        }

        tx.Commit();
    }

    /// <summary>The meeting going on at <paramref name="at"/> (5 minutes of slack each side), the one that started closest.</summary>
    public Meeting? At(DateTimeOffset at) =>
        Read("SELECT uid, starts_at, ends_at, title, attendees, organizer, location FROM calendar_events WHERE starts_at <= $hi AND ends_at >= $lo",
                ("$hi", Db.Time(at.AddMinutes(5))), ("$lo", Db.Time(at.AddMinutes(-5))))
            .OrderBy(m => Math.Abs((m.Start - at).TotalSeconds)).FirstOrDefault();

    /// <summary>Meetings starting within the next <paramref name="within"/>.</summary>
    public IReadOnlyList<Meeting> Upcoming(DateTimeOffset now, TimeSpan within) =>
        Read("SELECT uid, starts_at, ends_at, title, attendees, organizer, location FROM calendar_events WHERE starts_at >= $now AND starts_at <= $until ORDER BY starts_at",
            ("$now", Db.Time(now)), ("$until", Db.Time(now + within)));

    private List<Meeting> Read(string sql, params (string, object?)[] args)
    {
        using var cmd = Db.Command(db, sql, null, args);
        using var r = cmd.ExecuteReader();
        var list = new List<Meeting>();
        while (r.Read())
        {
            list.Add(new Meeting(r.GetString(0), Db.ReadTime(r.GetString(1)), Db.ReadTime(r.GetString(2)), r.GetString(3),
                Db.JsonList(r.GetString(4)), r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6)));
        }

        return list;
    }
}
