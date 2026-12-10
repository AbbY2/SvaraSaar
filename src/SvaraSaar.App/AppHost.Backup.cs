using System.Text.Json;
using Microsoft.Data.Sqlite;
using SvaraSaar.Core;
using SvaraSaar.Data;

namespace SvaraSaar.App;

/// <summary>Automatic encrypted backups, and restoring one (applied at the next start, before the database opens).</summary>
public sealed partial class AppHost
{
    /// <summary>The backup password is kept with DPAPI so daily backups can use it without asking.</summary>
    public const string BackupPasswordName = "backup-password";
    private const string RestorePasswordName = "restore-password";
    private static readonly TimeSpan BackupEvery = TimeSpan.FromHours(23);
    private readonly SemaphoreSlim _backupGate = new(1, 1);

    /// <summary>What happened to a restore chosen before this start (shown once in Settings), or null.</summary>
    public string? RestoreOutcome { get; }

    /// <summary>Why the last automatic backup failed, or null.</summary>
    public string? BackupError { get; private set; }

    public string BackupFolder => Settings.Backup.Folder is { Length: > 0 } f ? f : Paths.BackupsDir;

    public bool HasBackupPassword => new SecretStore(Paths.SecretsPath).Get(BackupPasswordName) is { Length: > 0 };

    public void SetBackupPassword(string? password) => new SecretStore(Paths.SecretsPath).Set(BackupPasswordName, string.IsNullOrEmpty(password) ? null : password);

    public IReadOnlyList<BackupInfo> Backups() => DatabaseBackup.List(BackupFolder);

    /// <summary>Make a backup now (with the backup password if one is set), then remove the oldest beyond the limit.</summary>
    public async Task<BackupInfo> BackupNowAsync(CancellationToken ct = default)
    {
        await _backupGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var info = await Task.Run(() =>
            {
                using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
                var made = DatabaseBackup.Create(db, BackupFolder, DbKey, new SecretStore(Paths.SecretsPath).Get(BackupPasswordName), DateTimeOffset.Now);
                DatabaseBackup.Prune(BackupFolder, Settings.Backup.Keep);
                return made;
            }, ct).ConfigureAwait(false);
            Events.Log("backup", $"{info.Name} ({info.Bytes / 1024:N0} KB{(info.Portable ? ", password" : "")})");
            AppLog.Info($"backup written: {info.Path}");
            BackupError = null;
            Raise();
            return info;
        }
        finally
        {
            _backupGate.Release();
        }
    }

    /// <summary>
    /// Check a backup now (so a wrong password or a damaged file is reported straight away), then mark it to be put in
    /// place at the next start. <paramref name="password"/> is needed for password backups.
    /// </summary>
    public void ScheduleRestore(BackupInfo backup, string? password)
    {
        ArgumentNullException.ThrowIfNull(backup);
        DatabaseBackup.Check(backup.Path, backup.Portable ? password ?? "" : DbKey);
        var secrets = new SecretStore(Paths.SecretsPath);
        secrets.Set(RestorePasswordName, backup.Portable ? password : null);
        File.WriteAllText(Paths.PendingRestorePath, JsonSerializer.Serialize(new PendingRestore(backup.Path, backup.Portable)));
        Events.Log("restore_scheduled", backup.Name);
    }

    /// <summary>
    /// Put a chosen backup in place. Runs at start before any connection is opened; never throws (a failed restore
    /// leaves the database as it was and says why).
    /// </summary>
    public static string? ApplyPendingRestore(AppPaths paths, string dbKey)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!File.Exists(paths.PendingRestorePath))
        {
            return null;
        }

        var secrets = new SecretStore(paths.SecretsPath);
        try
        {
            var pending = JsonSerializer.Deserialize<PendingRestore>(File.ReadAllText(paths.PendingRestorePath))
                          ?? throw new InvalidDataException("The restore request is empty.");
            var key = pending.Portable ? secrets.Get(RestorePasswordName) ?? "" : dbKey;
            var kept = DatabaseBackup.Restore(pending.Path, key, paths.DatabasePath, dbKey, DateTimeOffset.Now);
            AppLog.Info($"restored {pending.Path}; the replaced database was kept as {kept}");
            return $"Restored {Path.GetFileName(pending.Path)}." + (kept is null ? "" : $" The database it replaced is kept as {Path.GetFileName(kept)} in {paths.DataDir}.");
        }
#pragma warning disable CA1031 // A failed restore must not stop SvaraSaar from starting on the database it has.
        catch (Exception e)
#pragma warning restore CA1031
        {
            AppLog.Error("restore failed", e);
            return e is IOException && e is not InvalidDataException
                ? $"The restore did not run: {e.Message} If Claude Code is open (it reads SvaraSaar through MCP), close it and restore again."
                : $"The restore did not run: {e.Message}";
        }
        finally
        {
            secrets.Set(RestorePasswordName, null);
            File.Delete(paths.PendingRestorePath);
        }
    }

    /// <summary>
    /// When the database cannot be opened at all: the newest backup locked with this PC's key, to offer on the error screen.
    /// </summary>
    public static BackupInfo? NewestLocalBackup(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string? folder = null;
        try
        {
            folder = Data.SettingsFile.Load(paths.SettingsPath).Backup.Folder;
        }
#pragma warning disable CA1031 // Unreadable settings: fall back to the default folder.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        return DatabaseBackup.List(folder is { Length: > 0 } ? folder : paths.BackupsDir).FirstOrDefault(b => !b.Portable);
    }

    /// <summary>From the error screen: mark the newest local backup to be restored at the next start.</summary>
    public static void ScheduleRestoreWithoutHost(AppPaths paths, BackupInfo backup)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(backup);
        File.WriteAllText(paths.PendingRestorePath, JsonSerializer.Serialize(new PendingRestore(backup.Path, false)));
    }

    /// <summary>Once a day, while no call is being noted, make a backup (and keep only the newest few).</summary>
    private async Task RunBackupLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(20));
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(3), _stop.Token).ConfigureAwait(false);   // let start-up work finish first
            do
            {
                if (!Settings.Backup.Automatic || Session?.Listening == true)
                {
                    continue;
                }

                try
                {
                    var backups = Backups();
                    if (backups.Count == 0 || DateTimeOffset.Now - backups[0].At >= BackupEvery)
                    {
                        await BackupNowAsync(_stop.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
                {
                    BackupError = $"The last automatic backup failed: {e.Message}";
                    AppLog.Error("automatic backup failed", e);
                    Raise();
                }
            }
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private sealed record PendingRestore(string Path, bool Portable);
}
