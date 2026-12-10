using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SvaraSaar.Data;

/// <summary>Small helpers for writing and reading the stored text formats.</summary>
internal static class Db
{
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    public static string Time(DateTimeOffset value) =>
        value.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture);

    public static DateTimeOffset ReadTime(string value) =>
        new(DateTime.ParseExact(value, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal), TimeSpan.Zero);

    public static string Day(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateOnly ReadDay(string value) => DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string EnumText<T>(T value)
        where T : struct, Enum => Core.Model.EnumNames.ToText(value);

    public static T? ParseEnum<T>(string? text)
        where T : struct, Enum => Core.Model.EnumNames.Parse<T>(text);

    public static string Json<T>(T value) => System.Text.Json.JsonSerializer.Serialize(value);

    public static List<string> JsonList(string? text) =>
        string.IsNullOrEmpty(text) ? [] : System.Text.Json.JsonSerializer.Deserialize<List<string>>(text) ?? [];

    public static SqliteCommand Command(SqliteConnection connection, string sql, SqliteTransaction? tx, params (string Name, object? Value)[] args)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (name, value) in args)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return cmd;
    }
}
