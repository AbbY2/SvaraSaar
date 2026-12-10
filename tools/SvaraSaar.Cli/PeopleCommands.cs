using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Data;

namespace SvaraSaar.Cli;

internal static class PeopleCommands
{
    public static int List()
    {
        using var db = Open();
        var people = new SpeakerStore(db).People();
        if (people.Count == 0)
        {
            Console.WriteLine("No voices yet. They appear after `listen` or `transcribe --save` with speaker ID on.");
        }

        foreach (var p in people)
        {
            var kind = p.Kind switch { SpeakerKind.Me => " (you)", SpeakerKind.Auto => " (unnamed)", _ => "" };
            Console.WriteLine($"#{p.Id} {p.Name}{kind}: {p.Seconds:0} s in {p.Conversations} conversation(s)");
            foreach (var line in p.RecentLines)
            {
                Console.WriteLine($"     “{(line.Length > 90 ? line[..90] + "…" : line)}”");
            }
        }

        return 0;
    }

    public static int Rename(long id, string name, bool me)
    {
        using var db = Open();
        var s = new SpeakerStore(db).Rename(id, name, me ? SpeakerKind.Me : SpeakerKind.Named);
        Console.WriteLine($"#{s.Id} is now {s.Name}{(me ? " (you)" : "")}.");
        return 0;
    }

    public static int Merge(long from, long into)
    {
        using var db = Open();
        var s = new SpeakerStore(db).Merge(from, into);
        Console.WriteLine($"Merged #{from} into #{s.Id} {s.Name}.");
        return 0;
    }

    private static Microsoft.Data.Sqlite.SqliteConnection Open()
    {
        var paths = new AppPaths();
        paths.EnsureCreated();
        return SvaraSaarDatabase.Open(paths.DatabasePath, DatabaseKey.GetOrCreate(paths.DatabaseKeyPath));
    }
}
