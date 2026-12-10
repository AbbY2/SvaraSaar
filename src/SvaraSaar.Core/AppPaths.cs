namespace SvaraSaar.Core;

/// <summary>Where SvaraSaar keeps its files. Set SVARASAAR_DATA_DIR to use another folder (tests, portable use).</summary>
public sealed class AppPaths
{
    public AppPaths(string? dataDir = null)
    {
        DataDir = dataDir
            ?? Environment.GetEnvironmentVariable("SVARASAAR_DATA_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SvaraSaar");
    }

    public string DataDir { get; }
    public string DatabasePath => Path.Combine(DataDir, "svarasaar.db");
    public string DatabaseKeyPath => Path.Combine(DataDir, "svarasaar.key");
    public string SecretsPath => Path.Combine(DataDir, "secrets.dpapi");
    public string SettingsPath => Path.Combine(DataDir, "settings.json");
    public string QueueDir => Path.Combine(DataDir, "queue");
    public string AudioDir => Path.Combine(DataDir, "audio");
    public string ModelsDir => Path.Combine(DataDir, "models");
    public string LogsDir => Path.Combine(DataDir, "logs");
    public string ExportsDir => Path.Combine(DataDir, "exports");
    public string BackupsDir => Path.Combine(DataDir, "backups");

    /// <summary>A restore chosen in the app, applied at the next start before anything opens the database.</summary>
    public string PendingRestorePath => Path.Combine(DataDir, "restore-pending.json");

    public void EnsureCreated()
    {
        foreach (var dir in new[] { DataDir, QueueDir, AudioDir, ModelsDir, LogsDir, ExportsDir })
        {
            Directory.CreateDirectory(dir);
        }
    }
}
