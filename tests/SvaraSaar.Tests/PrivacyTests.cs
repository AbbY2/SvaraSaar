using System.IO.Compression;
using Microsoft.Data.Sqlite;
using SvaraSaar.Ai;
using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Core.Speakers;
using SvaraSaar.Data;

namespace SvaraSaar.Tests;

public sealed class PrivacyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;

    public PrivacyTests()
    {
        _paths = new AppPaths(_dir);
        _paths.EnsureCreated();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private SqliteConnection Open() => SvaraSaarDatabase.Open(_paths.DatabasePath, DatabaseKey.GetOrCreate(_paths.DatabaseKeyPath));

    private static void Seed(SqliteConnection db)
    {
        var speakers = new SpeakerStore(db);
        var meera = speakers.Create(SpeakerMatcher.Normalize([1, 0, 0]), 3, "Meera", SpeakerKind.Named);
        // Today at noon local time, so the line and the to-do fall on the same day whenever the test runs.
        var noon = DateTime.Today.AddHours(12);
        var t = new DateTimeOffset(noon, TimeZoneInfo.Local.GetUtcOffset(noon));
        var conversations = new ConversationStore(db, new ConversationSettings());
        var conv = conversations.AddSegment(new NewSegment(t, t.AddSeconds(4), AudioSourceKind.Call, "invoice API timeout ho raha hai", SpeakerId: meera)).ConversationId;
        new NotesStore(db).AddTodo(new Todo(0, DateOnly.FromDateTime(noon), "Check invoice API timeout", "", TodoKind.BugFix, "P1", "me",
            null, "Other", TodoStatus.Open, ConversationId: conv));
    }

    [Fact]
    public void Export_has_every_table_and_day_page_but_no_voice_fingerprints()
    {
        using (var db = Open())
        {
            Seed(db);
            var r = DataPortability.ExportAll(db, Path.Combine(_paths.ExportsDir, "x.zip"));
            Assert.Equal((1, 1, 1), (r.Rows["segments"], r.Rows["speakers"], r.Rows["todos"]));
            Assert.Equal(1, r.Days);
            Assert.Contains(new EventLog(db).Recent(), e => e.Kind == "export_all");
        }

        using var zip = ZipFile.OpenRead(Path.Combine(_paths.ExportsDir, "x.zip"));
        Assert.Contains(zip.Entries, e => e.FullName == "data/segments.json");
        Assert.Contains(zip.Entries, e => e.FullName.StartsWith("days/", StringComparison.Ordinal) && e.FullName.EndsWith(".md", StringComparison.Ordinal));
        using var reader = new StreamReader(zip.GetEntry("data/speakers.json")!.Open());
        var speakers = reader.ReadToEnd();
        Assert.Contains("Meera", speakers, StringComparison.Ordinal);
        Assert.DoesNotContain("centroid", speakers, StringComparison.Ordinal);
        using var segReader = new StreamReader(zip.GetEntry("data/segments.json")!.Open());
        Assert.Contains("invoice API timeout", segReader.ReadToEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void Delete_all_erases_personal_data_and_keeps_models_and_exports()
    {
        using (var db = Open())
        {
            Seed(db);
        }

        SettingsFile.Save(_paths.SettingsPath, new SvaraSaarSettings());
        new SecretStore(_paths.SecretsPath).Set("openai", "sk-test");
        File.WriteAllText(Path.Combine(_paths.QueueDir, "1_2_me.wav"), "x");
        File.WriteAllText(Path.Combine(_paths.ModelsDir, "model.bin"), "x");
        File.WriteAllText(Path.Combine(_paths.ExportsDir, "old.zip"), "x");
        Directory.CreateDirectory(_paths.BackupsDir);
        var localBackup = Path.Combine(_paths.BackupsDir, "svarasaar-backup-2026-11-10-090000.ssbak");
        File.WriteAllText(localBackup, "x");
        var oneDrive = Path.Combine(_dir, "OneDrive", "Backups");
        Directory.CreateDirectory(oneDrive);
        var offPcBackup = Path.Combine(oneDrive, "svarasaar-backup-2026-11-10-090000-portable.ssbak");
        File.WriteAllText(offPcBackup, "x");
        File.WriteAllText(Path.Combine(oneDrive, "tax-2026.pdf"), "x");

        var r = DataPortability.DeleteAll(_paths, oneDrive);

        Assert.False(File.Exists(localBackup));                     // backups hold transcripts too
        Assert.False(File.Exists(offPcBackup));
        Assert.True(File.Exists(Path.Combine(oneDrive, "tax-2026.pdf")));   // other files in that folder are not touched

        Assert.False(File.Exists(_paths.DatabasePath));
        Assert.False(File.Exists(_paths.DatabaseKeyPath));
        Assert.False(File.Exists(_paths.SettingsPath));
        Assert.False(File.Exists(_paths.SecretsPath));
        Assert.False(Directory.Exists(_paths.QueueDir));
        Assert.True(File.Exists(Path.Combine(_paths.ModelsDir, "model.bin")));
        Assert.True(File.Exists(Path.Combine(_paths.ExportsDir, "old.zip")));
        Assert.Contains(_paths.DatabasePath, r.Deleted);

        using var fresh = Open();                                   // the app starts again with an empty database
        Assert.Empty(new NotesStore(fresh).ListTodos());
    }

    [Fact]
    public void Forgetting_a_voice_deletes_the_fingerprint_but_keeps_the_words()
    {
        using var db = Open();
        Seed(db);
        var speakers = new SpeakerStore(db);
        var id = speakers.People().Single().Id;

        speakers.Forget(id);

        Assert.Empty(speakers.People());
        Assert.Empty(speakers.Voices());
        var line = Assert.Single(new ConversationStore(db, new ConversationSettings()).LatestLines(5));
        Assert.Equal(("", "invoice API timeout ho raha hai"), (line.Speaker, line.Text));
    }

    [Fact]
    public void Marked_moments_appear_in_the_handoff_with_what_was_said()
    {
        using var db = Open();
        Seed(db);
        var events = new EventLog(db);
        events.Log("moment_marked", "zoom");
        var page = new DailyHandoff(new ConversationStore(db, new ConversationSettings()), new NotesStore(db), null, events)
            .Build(DateOnly.FromDateTime(DateTime.Now));
        Assert.Contains("## Moments you marked (1)", page, StringComparison.Ordinal);
        Assert.Contains("(zoom)", page, StringComparison.Ordinal);
    }
}
