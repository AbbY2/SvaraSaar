using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SvaraSaar.Data;

/// <summary>One backup file. <see cref="Portable"/> copies are locked with your backup password and open on any PC;
/// the others are locked with this PC's database key and open only here.</summary>
public sealed record BackupInfo(string Path, DateTimeOffset At, long Bytes, bool Portable)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// Encrypted copies of the database. A copy is made with <c>VACUUM INTO</c> (a consistent snapshot while the app keeps
/// writing; SQLite3 Multiple Ciphers encrypts it with the same key), then optionally re-keyed with a backup password,
/// then opened again and checked before it counts. Restoring writes the copy next to the database, re-keys it to this
/// PC's key, checks it, and only then swaps it in, keeping the old file as <c>svarasaar.db.before-restore-…</c>.
/// </summary>
public static class DatabaseBackup
{
    public const string Prefix = "svarasaar-backup-";
    public const string Extension = ".ssbak";
    private const string PortableTag = "-portable";

    /// <summary>Copy the database behind <paramref name="source"/> into <paramref name="folder"/>.</summary>
    public static BackupInfo Create(SqliteConnection source, string folder, string sourceKey, string? password, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(source);
        Directory.CreateDirectory(folder);
        var portable = !string.IsNullOrEmpty(password);
        var stamp = now.ToLocalTime().ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture);
        var path = System.IO.Path.Combine(folder, Prefix + stamp + (portable ? PortableTag : "") + Extension);
        var tmp = path + ".part";
        File.Delete(tmp);
        try
        {
            using (var cmd = source.CreateCommand())
            {
                cmd.CommandText = "VACUUM INTO $path";
                cmd.Parameters.AddWithValue("$path", tmp);
                cmd.ExecuteNonQuery();
            }

            if (portable)
            {
                Rekey(tmp, sourceKey, password!);
            }

            Check(tmp, portable ? password! : sourceKey);
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(tmp);
        }

        return new BackupInfo(path, now, new FileInfo(path).Length, portable);
    }

    /// <summary>The backups in a folder, newest first. Files that are not ours are ignored.</summary>
    public static IReadOnlyList<BackupInfo> List(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var list = new List<BackupInfo>();
        foreach (var file in Directory.EnumerateFiles(folder, Prefix + "*" + Extension))
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(file)[Prefix.Length..];
            var portable = name.EndsWith(PortableTag, StringComparison.Ordinal);
            var stamp = portable ? name[..^PortableTag.Length] : name;
            if (DateTime.TryParseExact(stamp, "yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at))
            {
                list.Add(new BackupInfo(file, new DateTimeOffset(at), new FileInfo(file).Length, portable));
            }
        }

        return [.. list.OrderByDescending(b => b.At)];
    }

    /// <summary>Keep the newest <paramref name="keep"/> backups and delete the rest. Returns how many were deleted.</summary>
    public static int Prune(string folder, int keep)
    {
        var old = List(folder).Skip(Math.Max(1, keep)).ToList();
        foreach (var b in old)
        {
            File.Delete(b.Path);
        }

        return old.Count;
    }

    /// <summary>Delete every backup in a folder (for "delete all my data"). Returns the deleted paths.</summary>
    public static IReadOnlyList<string> DeleteAll(string folder)
    {
        var deleted = new List<string>();
        foreach (var b in List(folder))
        {
            File.Delete(b.Path);
            deleted.Add(b.Path);
        }

        return deleted;
    }

    /// <summary>
    /// Open a backup with its key and check it: readable, intact, and a SvaraSaar database. Returns its schema version.
    /// Throws <see cref="InvalidDataException"/> with a plain reason when it cannot be used.
    /// </summary>
    public static int Check(string path, string key)
    {
        try
        {
            using var c = OpenRaw(path, key, readOnly: true);
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA quick_check";
            var result = cmd.ExecuteScalar() as string;
            if (result != "ok")
            {
                throw new InvalidDataException($"The backup is damaged ({result}).");
            }

            cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name IN ('conversations', 'segments', 'notes')";
            if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) != 3)
            {
                throw new InvalidDataException("This file is not a SvaraSaar backup.");
            }

            cmd.CommandText = "PRAGMA user_version";
            var version = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (version > Schema.LatestVersion)
            {
                throw new InvalidDataException("This backup was made by a newer SvaraSaar. Update SvaraSaar first.");
            }

            return version;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 26)   // SQLITE_NOTADB: wrong key
        {
            throw new InvalidDataException("The backup cannot be opened with this key or password.", ex);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>
    /// Put a backup in place of the database at <paramref name="dbPath"/>. The backup is checked with
    /// <paramref name="backupKey"/> (this PC's key, or the backup password), re-keyed to <paramref name="dbKey"/> and checked
    /// again before the swap. Every connection to the database must be closed. Returns where the old file was kept (or null).
    /// </summary>
    public static string? Restore(string backupPath, string backupKey, string dbPath, string dbKey, DateTimeOffset now)
    {
        Check(backupPath, backupKey);
        var incoming = dbPath + ".restoring";
        File.Copy(backupPath, incoming, overwrite: true);
        try
        {
            if (backupKey != dbKey)
            {
                Rekey(incoming, backupKey, dbKey);
            }

            Check(incoming, dbKey);
            SqliteConnection.ClearAllPools();
            string? kept = null;
            if (File.Exists(dbPath))
            {
                // Fold the WAL into the old file first so the kept copy is whole, then set it aside.
                kept = dbPath + ".before-restore-" + now.ToLocalTime().ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture);
                try
                {
                    using var old = OpenRaw(dbPath, dbKey, readOnly: false);
                    using var cmd = old.CreateCommand();
                    cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
                    cmd.ExecuteNonQuery();
                }
                catch (SqliteException)
                {
                    // A damaged database is exactly why people restore: keep it as it is.
                }

                SqliteConnection.ClearAllPools();
                File.Move(dbPath, kept);
            }

            foreach (var side in new[] { dbPath + "-wal", dbPath + "-shm" })
            {
                if (File.Exists(side))
                {
                    if (kept is not null)
                    {
                        File.Move(side, kept + side[dbPath.Length..], overwrite: true);
                    }
                    else
                    {
                        File.Delete(side);
                    }
                }
            }

            File.Move(incoming, dbPath);
            return kept;
        }
        finally
        {
            File.Delete(incoming);
        }
    }

    private static void Rekey(string path, string oldKey, string newKey)
    {
        using var c = OpenRaw(path, oldKey, readOnly: false);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode = DELETE";   // re-keying is not allowed in WAL mode
        cmd.ExecuteNonQuery();
        cmd.CommandText = "PRAGMA rekey = " + Quote(newKey);
        cmd.ExecuteNonQuery();
    }

    private static SqliteConnection OpenRaw(string path, string key, bool readOnly)
    {
        SvaraSaarDatabase.EnsureNativeLibrary();
        var c = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            Pooling = false,
            Password = key,
        }.ToString());
        c.Open();
        return c;
    }

    private static string Quote(string s) => "'" + s.Replace("'", "''", StringComparison.Ordinal) + "'";
}
