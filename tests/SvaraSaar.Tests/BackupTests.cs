using Microsoft.Data.Sqlite;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Tests;

public sealed class BackupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-backup-tests-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 11, 11, 14, 30, 0, TimeSpan.FromHours(5.5));

    public BackupTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private string Db => Path.Combine(_dir, "svarasaar.db");
    private string Folder => Path.Combine(_dir, "backups");

    private static long Add(SqliteConnection c, string text)
    {
        var t = DateTimeOffset.UtcNow;
        return new ConversationStore(c, new ConversationSettings()).AddSegment(new NewSegment(t, t.AddSeconds(2), AudioSourceKind.Me, text)).Id;
    }

    private static List<string> Texts(string path, string key)
    {
        using var c = SvaraSaarDatabase.Open(path, key);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT text FROM segments ORDER BY id";
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read())
        {
            list.Add(r.GetString(0));
        }

        return list;
    }

    [Fact]
    public void Backup_is_an_encrypted_checked_copy_that_needs_this_pcs_key()
    {
        BackupInfo info;
        using (var c = SvaraSaarDatabase.Open(Db, "pc-key"))
        {
            Add(c, "invoice API timeout aa raha hai");
            info = DatabaseBackup.Create(c, Folder, "pc-key", password: null, Now);
            Add(c, "said after the backup");
        }

        Assert.False(info.Portable);
        Assert.True(info.Bytes > 0);
        // Named in the PC's local time: 14:30 in India, 09:00 on a UTC build machine.
        Assert.Equal($"svarasaar-backup-{Now.ToLocalTime():yyyy-MM-dd-HHmmss}.ssbak", info.Name);
        var bytes = File.ReadAllBytes(info.Path);
        Assert.DoesNotContain("SQLite format 3", System.Text.Encoding.ASCII.GetString(bytes, 0, 16), StringComparison.Ordinal);
        using (var live = SvaraSaarDatabase.Open(Db, "pc-key"))
        {
            Assert.Equal(SvaraSaarDatabase.SchemaVersion(live), DatabaseBackup.Check(info.Path, "pc-key"));
        }

        Assert.Throws<InvalidDataException>(() => DatabaseBackup.Check(info.Path, "another-pc"));
        Assert.Equal(["invoice API timeout aa raha hai"], Texts(info.Path, "pc-key"));
        Assert.Empty(Directory.GetFiles(Folder, "*.part"));
    }

    [Fact]
    public void Password_backup_opens_with_the_password_only_and_restores_on_a_new_pc()
    {
        string backup;
        using (var c = SvaraSaarDatabase.Open(Db, "old-pc-key"))
        {
            Add(c, "budget paanch lakh tak approve hua");
            backup = DatabaseBackup.Create(c, Folder, "old-pc-key", "it's a backup password", Now).Path;
        }

        Assert.EndsWith("-portable.ssbak", backup, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => DatabaseBackup.Check(backup, "old-pc-key"));
        DatabaseBackup.Check(backup, "it's a backup password");

        // A new PC: empty database with its own key; the restore re-keys the copy to it.
        var newDb = Path.Combine(_dir, "new", "svarasaar.db");
        Directory.CreateDirectory(Path.GetDirectoryName(newDb)!);
        using (var c = SvaraSaarDatabase.Open(newDb, "new-pc-key"))
        {
            Add(c, "fresh install");
        }

        var kept = DatabaseBackup.Restore(backup, "it's a backup password", newDb, "new-pc-key", Now);
        Assert.Equal(["budget paanch lakh tak approve hua"], Texts(newDb, "new-pc-key"));
        Assert.NotNull(kept);
        Assert.Equal(["fresh install"], Texts(kept!, "new-pc-key"));     // the replaced database is kept, whole
        Assert.False(File.Exists(newDb + ".restoring"));
    }

    [Fact]
    public void Restore_replaces_the_live_database_and_a_damaged_backup_is_refused_untouched()
    {
        string backup;
        using (var c = SvaraSaarDatabase.Open(Db, "pc-key"))
        {
            Add(c, "before");
            backup = DatabaseBackup.Create(c, Folder, "pc-key", null, Now).Path;
            Add(c, "after");
        }

        // Damage a copy: flip bytes in the middle of the file.
        var broken = Path.Combine(Folder, "svarasaar-backup-2026-11-12-090000.ssbak");
        var bytes = File.ReadAllBytes(backup);
        for (var i = 4096; i < Math.Min(bytes.Length, 8192); i++)
        {
            bytes[i] ^= 0x5A;
        }

        File.WriteAllBytes(broken, bytes);
        Assert.Throws<InvalidDataException>(() => DatabaseBackup.Restore(broken, "pc-key", Db, "pc-key", Now));
        Assert.Equal(["before", "after"], Texts(Db, "pc-key"));             // nothing changed

        DatabaseBackup.Restore(backup, "pc-key", Db, "pc-key", Now);
        Assert.Equal(["before"], Texts(Db, "pc-key"));
    }

    [Fact]
    public void Listing_pruning_and_delete_all_touch_only_backup_files()
    {
        Directory.CreateDirectory(Folder);
        foreach (var day in new[] { 5, 6, 7, 8, 9 })
        {
            File.WriteAllText(Path.Combine(Folder, $"svarasaar-backup-2026-11-0{day}-100000.ssbak"), "x");
        }

        File.WriteAllText(Path.Combine(Folder, "svarasaar-backup-2026-11-10-100000-portable.ssbak"), "x");
        File.WriteAllText(Path.Combine(Folder, "holiday-photo.jpg"), "x");
        File.WriteAllText(Path.Combine(Folder, "svarasaar-backup-notes.ssbak"), "x");      // not a date: not ours

        var list = DatabaseBackup.List(Folder);
        Assert.Equal(6, list.Count);
        Assert.True(list[0].Portable);
        Assert.Equal(new DateTime(2026, 11, 10, 10, 0, 0), list[0].At.DateTime);

        Assert.Equal(3, DatabaseBackup.Prune(Folder, keep: 3));
        Assert.Equal(["2026-11-10", "2026-11-09", "2026-11-08"], DatabaseBackup.List(Folder).Select(b => b.At.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal(3, DatabaseBackup.DeleteAll(Folder).Count);
        Assert.True(File.Exists(Path.Combine(Folder, "holiday-photo.jpg")));
        Assert.True(File.Exists(Path.Combine(Folder, "svarasaar-backup-notes.ssbak")));
    }
}

public sealed class LockPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 11, 15, 0, 0, TimeSpan.FromHours(5.5));

    [Fact]
    public void Locks_only_when_on_and_away_long_enough()
    {
        Assert.True(Core.LockPolicy.ShouldLock(true, 5, Now.AddMinutes(-5), Now));
        Assert.False(Core.LockPolicy.ShouldLock(true, 5, Now.AddMinutes(-4), Now));
        Assert.False(Core.LockPolicy.ShouldLock(false, 5, Now.AddHours(-3), Now));     // lock off
        Assert.False(Core.LockPolicy.ShouldLock(true, 5, null, Now));                  // never went away
        Assert.False(Core.LockPolicy.ShouldLock(true, 0, Now.AddSeconds(-20), Now));   // a file picker or the Hello prompt: under a minute
        Assert.True(Core.LockPolicy.ShouldLock(true, 0, Now.AddMinutes(-1), Now));
    }
}
