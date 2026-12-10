using Microsoft.Data.Sqlite;

namespace SvaraSaar.Data;

/// <summary>Use of one engine on one day: speech minutes or model tokens.</summary>
public sealed record UsageRow(DateOnly Day, string Kind, string Engine, int Requests, double AudioSeconds, long InputTokens, long OutputTokens)
{
    public long Tokens => InputTokens + OutputTokens;
}

/// <summary>
/// The usage meter's numbers: every speech-to-text window and every model call adds to its engine's row for the
/// day. Kept in the encrypted database (no text, only counts), exported with everything else.
/// </summary>
public sealed class UsageStore(SqliteConnection db)
{
    public void AddSpeech(DateOnly day, string engine, double audioSeconds) =>
        Add(day, "speech", engine, audioSeconds, 0, 0);

    public void AddModel(DateOnly day, string engine, long inputTokens, long outputTokens) =>
        Add(day, "model", engine, 0, inputTokens, outputTokens);

    /// <summary>Rows from <paramref name="from"/> to <paramref name="to"/>, newest day first.</summary>
    public IReadOnlyList<UsageRow> Between(DateOnly from, DateOnly to)
    {
        using var cmd = Db.Command(db,
            "SELECT local_day, kind, engine, requests, audio_seconds, input_tokens, output_tokens FROM usage " +
            "WHERE local_day >= $a AND local_day <= $b ORDER BY local_day DESC, kind, engine", null, ("$a", Db.Day(from)), ("$b", Db.Day(to)));
        using var r = cmd.ExecuteReader();
        var rows = new List<UsageRow>();
        while (r.Read())
        {
            rows.Add(new UsageRow(Db.ReadDay(r.GetString(0)), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetDouble(4), r.GetInt64(5), r.GetInt64(6)));
        }

        return rows;
    }

    private void Add(DateOnly day, string kind, string engine, double seconds, long input, long output)
    {
        using var cmd = Db.Command(db,
            "INSERT INTO usage(local_day, kind, engine, requests, audio_seconds, input_tokens, output_tokens) VALUES ($d, $k, $e, 1, $s, $i, $o) " +
            "ON CONFLICT(local_day, kind, engine) DO UPDATE SET requests = requests + 1, audio_seconds = audio_seconds + $s, " +
            "input_tokens = input_tokens + $i, output_tokens = output_tokens + $o", null,
            ("$d", Db.Day(day)), ("$k", kind), ("$e", string.IsNullOrWhiteSpace(engine) ? "unknown" : engine), ("$s", seconds), ("$i", input), ("$o", output));
        cmd.ExecuteNonQuery();
    }
}
