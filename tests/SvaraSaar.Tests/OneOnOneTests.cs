using Microsoft.Data.Sqlite;
using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Tests;

public sealed class OneOnOneTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 11, 27);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));

    public OneOnOneTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static Todo Todo(long id, string title, string owner, long? conversation = null, string priority = "none", DateOnly? due = null, DateOnly? day = null) =>
        new(id, day ?? Today.AddDays(-3), title, "", TodoKind.Other, priority, owner, due, "Work", TodoStatus.Open, ConversationId: conversation);

    [Fact]
    public void The_brief_lists_what_they_owe_what_you_owe_from_your_calls_and_recent_calls()
    {
        Conversation[] calls =
        [
            new(7, Today.AddDays(-1), default, default, ConversationStatus.Processed, "Client update and release notes", "Priya sends the client update today."),
            new(3, new DateOnly(2026, 11, 20), default, default, ConversationStatus.Ended),
        ];
        Todo[] open =
        [
            Todo(1, "Send the client update", "Priya", 7, day: Today.AddDays(-1)),
            Todo(2, "Share the release notes", "me", 7, "P1", Today),
            Todo(3, "Fix the login captcha", "me", conversation: 99),          // from a call without Priya: not here
            Todo(4, "Review the merge request", "priya", priority: "P0"),      // owner case does not matter
            Todo(5, "Ask Rahul about the gateway key", "Rahul", 7),
        ];

        var brief = OneOnOneBrief.Build("Priya", calls, open, Today);

        Assert.Equal("""
            Priya: 1:1 prep (last talked yesterday)

            Priya owes you (2)
            • Review the merge request (P0, since Tue 24 Nov)
            • Send the client update (since Thu 26 Nov)

            You owe from your calls with Priya (1)
            • Share the release notes (P1, due today)

            Recent calls together (2)
            • Thu 26 Nov: Client update and release notes. Priya sends the client update today.
            • Fri 20 Nov: (no notes yet)
            """.ReplaceLineEndings(), brief.ReplaceLineEndings());
    }

    [Fact]
    public void Someone_never_heard_gets_a_readable_empty_brief()
    {
        var brief = OneOnOneBrief.Build("Meera", [], [], Today);
        Assert.StartsWith("Meera: 1:1 prep\n", brief.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("• No calls with Meera yet", brief, StringComparison.Ordinal);
        Assert.Equal(2, brief.Split("• Nothing open").Length - 1);
    }

    [Fact]
    public void Starred_lines_show_in_the_transcript_the_minutes_and_the_day_and_go_with_their_line()
    {
        using var db = SvaraSaarDatabase.Open(Path.Combine(_dir, "h.db"), "k");
        var conversations = new ConversationStore(db, new ConversationSettings());
        var notes = new NotesStore(db);
        var t0 = DateTimeOffset.UtcNow.AddHours(-1);
        var first = conversations.AddSegment(new NewSegment(t0, t0.AddSeconds(4), AudioSourceKind.Call, "Production deploy Monday, UAT first"));
        var second = conversations.AddSegment(new NewSegment(t0.AddSeconds(6), t0.AddSeconds(9), AudioSourceKind.Me, "theek hai"));
        var conv = first.ConversationId;
        var day = conversations.GetConversation(conv)!.LocalDay;

        Assert.True(conversations.ToggleHighlight(first.Id));
        Assert.Equal([true, false], conversations.Lines(conv).Select(l => l.Highlighted));
        var star = Assert.Single(conversations.Highlights(conv));
        Assert.Equal("Production deploy Monday, UAT first", star.Text);
        Assert.Single(conversations.Highlights(day: day));

        var minutes = Ai.MeetingMinutes.Build(conversations.GetConversation(conv)!, [], [], [], [], null, "Abby", TimeZoneInfo.Utc,
            conversations.Highlights(conv));
        Assert.Equal(t0.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " Call: Production deploy Monday, UAT first",
            Assert.Single(minutes.KeyMoments));
        Assert.Contains("## Key moments", Ai.MeetingMinutes.Markdown(minutes), StringComparison.Ordinal);
        Assert.Contains("Key moments you starred (1)", new Ai.DailyHandoff(conversations, notes).Build(day), StringComparison.Ordinal);

        Assert.False(conversations.ToggleHighlight(first.Id));         // unstar
        Assert.Empty(conversations.Highlights(conv));
        Assert.False(conversations.ToggleHighlight(9999));             // no such line: nothing starred

        conversations.ToggleHighlight(second.Id);
        conversations.DeleteTranscript(conv);                             // the line goes (retention, delete): so does its star
        Assert.Empty(conversations.Highlights());
    }

    [Fact]
    public void Calls_with_a_person_are_found_by_their_voice_or_by_name_in_the_notes()
    {
        using var db = SvaraSaarDatabase.Open(Path.Combine(_dir, "o.db"), "k");
        var conversations = new ConversationStore(db, new ConversationSettings());
        var speakers = new SpeakerStore(db);
        var priya = speakers.Create([1, 0], 3, "Priya", SpeakerKind.Named);
        var other = speakers.Create([0, 1], 3);
        var t0 = DateTimeOffset.UtcNow.AddDays(-2);
        var heard = conversations.AddSegment(new NewSegment(t0, t0.AddSeconds(4), AudioSourceKind.Call, "haan main bhej dungi", SpeakerId: priya)).ConversationId;
        var named = conversations.AddSegment(new NewSegment(t0.AddHours(3), t0.AddHours(3).AddSeconds(4), AudioSourceKind.Call, "theek hai", SpeakerId: other)).ConversationId;
        conversations.SaveResult(named, "Sprint planning", "Stories for Friday.", ["Abby", "Priya"], "Work", ConversationCategory.Work, ConversationStatus.Processed, []);
        var without = conversations.AddSegment(new NewSegment(t0.AddHours(6), t0.AddHours(6).AddSeconds(4), AudioSourceKind.Call, "ok", SpeakerId: other)).ConversationId;

        var found = conversations.ConversationsWith(priya, "priya").Select(c => c.Id).ToList();

        Assert.Equal([named, heard], found);                            // newest first; the call without her is left out
        Assert.DoesNotContain(without, found);
        Assert.Empty(conversations.ConversationsWith(null, "Pri"));     // a part of a name is not a match
    }
}
