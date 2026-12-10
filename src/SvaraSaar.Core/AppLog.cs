using System.Globalization;

namespace SvaraSaar.Core;

/// <summary>
/// A small error log in the logs folder (svarasaar.log, rotated at 1 MB, three old files kept). It records
/// start-ups, crashes and failures, never transcript text. Thread-safe; logging never throws.
/// </summary>
public static class AppLog
{
    private const long MaxBytes = 1_000_000;
    private const int Keep = 3;
    private static readonly Lock Gate = new();
    private static string? _path;

    /// <summary>Where the log goes; call once at start-up.</summary>
    public static void Start(string logsDir)
    {
        Directory.CreateDirectory(logsDir);
        _path = Path.Combine(logsDir, "svarasaar.log");
    }

    public static string? FilePath => _path;

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? error = null) =>
        Write("ERROR", error is null ? message : $"{message}: {error}");

    private static void Write(string level, string message)
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            lock (Gate)
            {
                if (File.Exists(_path) && new FileInfo(_path).Length > MaxBytes)
                {
                    for (var i = Keep - 1; i >= 1; i--)
                    {
                        var older = $"{_path}.{i}";
                        if (File.Exists(older))
                        {
                            File.Move(older, $"{_path}.{i + 1}", overwrite: true);
                        }
                    }

                    File.Move(_path, $"{_path}.1", overwrite: true);
                }

                File.AppendAllText(_path, string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} {level} {message}{Environment.NewLine}"));
            }
        }
#pragma warning disable CA1031 // Logging must never take the app down.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
