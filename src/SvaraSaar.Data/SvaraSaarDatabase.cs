using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SvaraSaar.Data;

/// <summary>
/// Opens the encrypted SQLite file (SQLite3 Multiple Ciphers), applies settings and runs migrations.
/// WAL mode lets the app and the MCP server process use the same file at the same time.
/// </summary>
public static class SvaraSaarDatabase
{
    private static readonly Lock InitLock = new();
    private static bool _initialised;

    /// <summary>Open (creating if needed) and migrate. <paramref name="key"/> null = unencrypted (tests only).</summary>
    public static SqliteConnection Open(string path, string? key)
    {
        EnsureNativeLibrary();
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };
        if (key is not null)
        {
            builder.Password = key;
        }

        var connection = new SqliteConnection(builder.ToString());
        try
        {
            connection.Open();
            Execute(connection, "PRAGMA busy_timeout = 10000; PRAGMA foreign_keys = ON;");
            Execute(connection, "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;");
            Migrate(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public static int SchemaVersion(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void Migrate(SqliteConnection connection)
    {
        var version = SchemaVersion(connection);
        for (var v = version; v < Schema.LatestVersion; v++)
        {
            using var tx = connection.BeginTransaction();
            Execute(connection, Schema.Migrations[v], tx);
            Execute(connection, $"PRAGMA user_version = {v + 1}", tx);
            tx.Commit();
        }
    }

    internal static void Execute(SqliteConnection connection, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    internal static void EnsureNativeLibrary()
    {
        lock (InitLock)
        {
            if (!_initialised)
            {
                SQLitePCL.Batteries_V2.Init();
                _initialised = true;
            }
        }
    }
}
