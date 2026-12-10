using SvaraSaar.Ai;
using SvaraSaar.Core;
using SvaraSaar.Data;

namespace SvaraSaar.Cli;

internal static class DataCommands
{
    public static int Export(string? to)
    {
        var paths = new AppPaths();
        paths.EnsureCreated();
        using var db = SvaraSaarDatabase.Open(paths.DatabasePath, DatabaseKey.GetOrCreate(paths.DatabaseKeyPath));
        var r = DataPortability.ExportAll(db, to ?? DataPortability.DefaultExportPath(paths));
        Console.WriteLine($"Exported to {r.Path}");
        Console.WriteLine("  " + string.Join(", ", r.Rows.Select(kv => $"{kv.Key} {kv.Value}")) + $", {r.Days} day page(s)");
        return 0;
    }

    public static int DeleteAll(bool yes)
    {
        var paths = new AppPaths();
        if (!yes)
        {
            Console.WriteLine($"This permanently deletes every transcript, note, to-do, person and voice fingerprint, plus settings and stored keys, in {paths.DataDir}.");
            Console.WriteLine("Models and export files are kept. Run `svarasaar data export` first if you want a copy.");
            Console.Write("Type DELETE to continue: ");
            if (Console.ReadLine()?.Trim() != "DELETE")
            {
                Console.WriteLine("Nothing deleted.");
                return 1;
            }
        }

        var r = DataPortability.DeleteAll(paths, SettingsFile.Load(paths.SettingsPath).Backup.Folder);
        Console.WriteLine($"Deleted {r.Deleted.Count} item(s):");
        r.Deleted.ToList().ForEach(d => Console.WriteLine("  " + d));
        Console.WriteLine("Kept: " + string.Join(", ", r.Kept));
        return 0;
    }

    public static int Forget(long id)
    {
        var paths = new AppPaths();
        using var db = SvaraSaarDatabase.Open(paths.DatabasePath, DatabaseKey.GetOrCreate(paths.DatabaseKeyPath));
        var store = new SpeakerStore(db);
        var name = store.Get(id)?.Name ?? throw new ArgumentException($"No person #{id}.");
        store.Forget(id);
        new EventLog(db).Log("voice_forgotten", $"#{id}");
        Console.WriteLine($"Forgot {name}: fingerprint and name deleted, their lines no longer say who spoke.");
        return 0;
    }
}
