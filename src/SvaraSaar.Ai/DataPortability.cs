using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SvaraSaar.Core;
using SvaraSaar.Data;

namespace SvaraSaar.Ai;

public sealed record ExportResult(string Path, IReadOnlyDictionary<string, int> Rows, int Days);

public sealed record DeleteResult(IReadOnlyList<string> Deleted, IReadOnlyList<string> Kept);

/// <summary>
/// The user's rights over their data (India's DPDP Act, and good practice anywhere): take all of it out in
/// open formats, or erase it. Voice fingerprints are left out of exports (they are only useful to this app
/// and are biometric-like data); names and talk time are included.
/// </summary>
public static class DataPortability
{
    private static readonly string[] Tables =
        ["conversations", "segments", "speakers", "topics", "topic_updates", "notes", "todos", "events", "processing_runs", "calendar_events", "usage", "compliance", "audit_log", "team_state", "shared_topics", "team_items", "team_members", "highlights"];

    private static readonly Dictionary<string, string[]> LeftOut = new() { ["speakers"] = ["centroid"] };

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>
    /// Write one ZIP: every table as JSON, one Markdown hand-off page per day, and a README. Returns what it wrote.
    /// </summary>
    public static ExportResult ExportAll(SqliteConnection db, string zipPath, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(zipPath))!);
        var rows = new Dictionary<string, int>();
        var tmp = zipPath + ".tmp";
        int days;
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            foreach (var table in Tables)
            {
                var data = ReadTable(db, table, LeftOut.GetValueOrDefault(table) ?? []);
                rows[table] = data.Count;
                Write(zip, $"data/{table}.json", JsonSerializer.Serialize(data, Json));
            }

            var handoff = new DailyHandoff(new ConversationStore(db, new Core.Settings.ConversationSettings(), zone), new NotesStore(db), zone);
            var dayList = DaysWithData(db);
            foreach (var day in dayList)
            {
                Write(zip, $"days/{day:yyyy-MM-dd}.md", handoff.Build(day));
            }

            days = dayList.Count;
            Write(zip, "README.txt",
                $"SvaraSaar export, {DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz}\r\n\r\n" +
                "data/*.json   every table: conversations, transcript lines (segments), people (speakers, without voice fingerprints),\r\n" +
                "              topics and their dated sections, notes, to-dos, events (meetings, consent, exports), AI runs.\r\n" +
                "days/*.md     the daily hand-off page for every day with data (personal items left out, as in the app).\r\n" +
                "Times are UTC (ISO 8601). local_day is your calendar day.\r\n");
        }

        File.Move(tmp, zipPath, overwrite: true);
        new EventLog(db).Log("export_all", Path.GetFileName(zipPath));
        return new ExportResult(zipPath, rows, days);
    }

    /// <summary>
    /// Erase everything personal: database (all transcripts, notes, people and fingerprints), its key, queued and
    /// kept audio, settings (your name and profile) and stored API keys. Models (not personal) and export files
    /// (you made them on purpose) are kept. Every database connection must be closed first.
    /// </summary>
    public static DeleteResult DeleteAll(AppPaths paths, string? backupFolder = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        SqliteConnection.ClearAllPools();
        // Backups hold the same transcripts, so they go too: only SvaraSaar's own backup files, in the default
        // folder and in the one chosen in Settings (left out: whatever else is in that folder).
        var deleted = new List<string>(DatabaseBackup.DeleteAll(paths.BackupsDir));
        if (backupFolder is { Length: > 0 } && !string.Equals(Path.GetFullPath(backupFolder), Path.GetFullPath(paths.BackupsDir), StringComparison.OrdinalIgnoreCase))
        {
            deleted.AddRange(DatabaseBackup.DeleteAll(backupFolder));
        }

        foreach (var file in new[]
                 {
                     paths.DatabasePath, paths.DatabasePath + "-wal", paths.DatabasePath + "-shm",
                     paths.DatabaseKeyPath, paths.SettingsPath, paths.SecretsPath,
                 })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
                deleted.Add(file);
            }
        }

        foreach (var dir in new[] { paths.QueueDir, paths.AudioDir })
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
                deleted.Add(dir);
            }
        }

        return new DeleteResult(deleted, [paths.ModelsDir, paths.ExportsDir]);
    }

    public static string DefaultExportPath(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return Path.Combine(paths.ExportsDir, string.Create(CultureInfo.InvariantCulture, $"svarasaar-export-{DateTime.Now:yyyy-MM-dd-HHmm}.zip"));
    }

    private static List<Dictionary<string, object?>> ReadTable(SqliteConnection db, string table, string[] skip)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT * FROM {table} ORDER BY rowid";
        using var r = cmd.ExecuteReader();
        var rows = new List<Dictionary<string, object?>>();
        while (r.Read())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < r.FieldCount; i++)
            {
                var name = r.GetName(i);
                if (!skip.Contains(name))
                {
                    row[name] = r.IsDBNull(i) ? null : r.GetValue(i) is byte[] ? "(binary left out)" : r.GetValue(i);
                }
            }

            rows.Add(row);
        }

        return rows;
    }

    private static List<DateOnly> DaysWithData(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT local_day FROM conversations UNION SELECT local_day FROM notes UNION SELECT local_day FROM todos ORDER BY 1";
        using var r = cmd.ExecuteReader();
        var days = new List<DateOnly>();
        while (r.Read())
        {
            days.Add(DateOnly.ParseExact(r.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        return days;
    }

    private static void Write(ZipArchive zip, string name, string text)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        stream.Write(Encoding.UTF8.GetBytes(text));
    }
}
