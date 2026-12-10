using Microsoft.Data.Sqlite;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Tests;

public sealed class DataTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
    private readonly List<SqliteConnection> _open = [];

    public DataTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var c in _open)
        {
            c.Dispose();
        }

        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private SqliteConnection Open(string? key = "test-key", string name = "t.db")
    {
        var c = SvaraSaarDatabase.Open(Path.Combine(_dir, name), key);
        _open.Add(c);
        return c;
    }

    private static readonly TimeZoneInfo India = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");

    [Fact]
    public void Database_is_encrypted_and_wrong_key_fails()
    {
        var path = Path.Combine(_dir, "secret.db");
        using (var c = SvaraSaarDatabase.Open(path, "right-key"))
        {
            Assert.Equal(8, SvaraSaarDatabase.SchemaVersion(c));   // v2 calendar, v3 usage, v4 compliance, v5 team, v6 meaning, v7 reminders, v8 highlights
            new ConversationStore(c, new ConversationSettings()).AddSegment(
                new NewSegment(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(2), AudioSourceKind.Me, "confidential plan"));
        }

        SqliteConnection.ClearAllPools();
        var bytes = File.ReadAllBytes(path);
        Assert.DoesNotContain("SQLite format 3", System.Text.Encoding.ASCII.GetString(bytes, 0, 16), StringComparison.Ordinal);
        Assert.ThrowsAny<SqliteException>(() => SvaraSaarDatabase.Open(path, "wrong-key").Dispose());
    }

    [Fact]
    public void Lines_join_by_gap_even_across_midnight_and_transcript_is_local_time()
    {
        var store = new ConversationStore(Open(), new ConversationSettings(), India);
        var t = new DateTimeOffset(2026, 11, 9, 23, 58, 0, TimeSpan.FromHours(5.5));
        var a = store.AddSegment(new NewSegment(t, t.AddSeconds(20), AudioSourceKind.Call, "pehle ye dekh lo"));
        var b = store.AddSegment(new NewSegment(t.AddMinutes(3), t.AddMinutes(3).AddSeconds(5), AudioSourceKind.Me, "haan main kar dunga"));
        var c = store.AddSegment(new NewSegment(t.AddMinutes(20), t.AddMinutes(20).AddSeconds(5), AudioSourceKind.Me, "new talk"));

        Assert.Equal(a.ConversationId, b.ConversationId);              // 23:58 and 00:01 stay together
        Assert.NotEqual(a.ConversationId, c.ConversationId);
        var conv = store.GetConversation(a.ConversationId)!;
        Assert.Equal(new DateOnly(2026, 11, 9), conv.LocalDay);
        Assert.Equal(t.AddMinutes(3).AddSeconds(5), conv.EndedAt);
        Assert.Equal("[23:58:00 call] pehle ye dekh lo\n[00:01:00 me] haan main kar dunga", store.Transcript(a.ConversationId));
    }

    [Fact]
    public void Idle_conversations_are_closed()
    {
        var store = new ConversationStore(Open(), new ConversationSettings());
        var t = new DateTimeOffset(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);
        var s = store.AddSegment(new NewSegment(t, t.AddSeconds(5), AudioSourceKind.Me, "hello"));
        Assert.Equal(0, store.CloseIdle(t.AddMinutes(2)));
        Assert.Equal(1, store.CloseIdle(t.AddMinutes(5)));
        Assert.Equal(ConversationStatus.Ended, store.GetConversation(s.ConversationId)!.Status);
    }

    [Fact]
    public void Search_finds_hindi_and_english_words()
    {
        var store = new ConversationStore(Open(), new ConversationSettings());
        var t = DateTimeOffset.UtcNow;
        store.AddSegment(new NewSegment(t, t.AddSeconds(3), AudioSourceKind.Call, "à¤²à¥€à¤¡ à¤‡à¤®à¥à¤ªà¥‹à¤°à¥à¤Ÿ à¤®à¥‡à¤‚ à¤¡à¥‡à¤Ÿà¤¾ à¤¨à¤¹à¥€à¤‚ à¤† à¤°à¤¹à¤¾"));
        store.AddSegment(new NewSegment(t.AddSeconds(5), t.AddSeconds(8), AudioSourceKind.Me, "LeadImportService email compare fix"));

        Assert.Single(store.Search("à¤¡à¥‡à¤Ÿà¤¾"));
        Assert.Single(store.Search("à¤¨à¤¹à¥€à¤‚ à¤†"));
        Assert.Single(store.Search("leadimport"));                     // prefix match, case-insensitive
        Assert.Empty(store.Search("invoice"));
        Assert.Empty(store.Search("   "));
    }

    [Fact]
    public void Meetings_list_by_range_with_their_lines_and_hits_find_their_meeting()
    {
        var store = new ConversationStore(Open(), new ConversationSettings(), India);
        var monday = new DateTimeOffset(2026, 11, 9, 10, 0, 0, TimeSpan.FromHours(5.5));
        var a1 = store.AddSegment(new NewSegment(monday, monday.AddSeconds(5), AudioSourceKind.Call, "invoice API timeout aa raha hai"));
        var a2 = store.AddSegment(new NewSegment(monday.AddMinutes(1), monday.AddMinutes(1).AddSeconds(4), AudioSourceKind.Me, "main dekh leta hoon"));
        var wednesday = monday.AddDays(2);
        var b = store.AddSegment(new NewSegment(wednesday, wednesday.AddSeconds(3), AudioSourceKind.Me, "sprint review"));

        Assert.Equal(2, store.ListConversations(new DateOnly(2026, 11, 9), new DateOnly(2026, 11, 11)).Count);
        Assert.Equal(b.ConversationId, Assert.Single(store.ListConversations(new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 11))).Id);

        var lines = store.Lines(a1.ConversationId);
        Assert.Equal([a1.Id, a2.Id], lines.Select(l => l.Id));
        Assert.All(lines, l => Assert.Equal(a1.ConversationId, l.ConversationId));

        Assert.Equal(a1.ConversationId, store.ConversationOf("segment", a2.Id));
        Assert.Equal(b.ConversationId, store.ConversationOfLine(b.Id));
        Assert.Null(store.ConversationOf("segment", 9999));
        Assert.Null(store.ConversationOf("segments; DROP TABLE segments", a1.Id));   // only known kinds reach the SQL
        Assert.Null(store.ConversationOf("note", 1));
    }
}
