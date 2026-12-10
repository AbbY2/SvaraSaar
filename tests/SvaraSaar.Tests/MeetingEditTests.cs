using Microsoft.Data.Sqlite;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Tests;

public sealed class MeetingEditTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));

    public MeetingEditTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static long Call(ConversationStore conversations, NotesStore notes, DateTimeOffset at, string text)
    {
        var line = conversations.AddSegment(new NewSegment(at, at.AddSeconds(4), AudioSourceKind.Call, text));
        var day = conversations.GetConversation(line.ConversationId)!.LocalDay;
        conversations.ToggleHighlight(line.Id);
        notes.AddNote(new Note(0, day, NoteType.Decision, "Deploy Monday", "{}", "Work", ConversationId: line.ConversationId));
        notes.AddTodo(new Todo(0, day, "Share release notes", "", TodoKind.Other, "none", "me", null, "Work", TodoStatus.Open, ConversationId: line.ConversationId));
        return line.ConversationId;
    }

    [Fact]
    public void A_meeting_can_be_renamed()
    {
        using var db = SvaraSaarDatabase.Open(Path.Combine(_dir, "m.db"), "k");
        var conversations = new ConversationStore(db, new ConversationSettings());
        var id = Call(conversations, new NotesStore(db), DateTimeOffset.UtcNow.AddHours(-2), "kal deploy karenge");

        Assert.True(conversations.Rename(id, "  Release sync  "));
        Assert.Equal("Release sync", conversations.GetConversation(id)!.Title);
        Assert.False(conversations.Rename(9999, "Nothing"));
        Assert.Throws<ArgumentException>(() => conversations.Rename(id, "   "));
    }

    [Fact]
    public void Two_halves_of_one_call_merge_into_the_earlier_meeting()
    {
        using var db = SvaraSaarDatabase.Open(Path.Combine(_dir, "m.db"), "k");
        var conversations = new ConversationStore(db, new ConversationSettings());
        var notes = new NotesStore(db);
        var t0 = DateTimeOffset.UtcNow.Date.AddHours(5);      // same local day in India and UTC
        var first = Call(conversations, notes, t0, "pehla hissa");
        var second = Call(conversations, notes, t0.AddMinutes(10), "doosra hissa");
        conversations.SaveResult(first, "Sprint planning", "", [], "Work", ConversationCategory.Work, ConversationStatus.Processed, []);
        conversations.SaveResult(second, "Sprint planning (part 2)", "", [], "Work", ConversationCategory.Work, ConversationStatus.Processed, []);

        Assert.Equal(first, conversations.MeetingBefore(second)?.Id);
        Assert.Null(conversations.MeetingBefore(first));

        Assert.True(conversations.Merge(first, second));

        Assert.Null(conversations.GetConversation(second));
        var merged = conversations.GetConversation(first)!;
        Assert.Equal("Sprint planning", merged.Title);
        Assert.Equal(ConversationStatus.Ended, merged.Status);                    // waiting for notes from the whole call
        Assert.Equal(t0.AddMinutes(10).AddSeconds(4), merged.EndedAt);
        Assert.Equal(["pehla hissa", "doosra hissa"], conversations.Lines(first).Select(l => l.Text));
        Assert.Equal(2, conversations.Highlights(first).Count);
        Assert.All(notes.ListTodos(null), t => Assert.Equal(first, t.ConversationId));
        Assert.Contains(conversations.AwaitingNotes(), c => c.Id == first);
        Assert.False(conversations.Merge(first, second));                         // already merged
        Assert.False(conversations.Merge(first, first));
    }

    [Fact]
    public void A_meeting_splits_at_a_line_into_two()
    {
        using var db = SvaraSaarDatabase.Open(Path.Combine(_dir, "m.db"), "k");
        var conversations = new ConversationStore(db, new ConversationSettings());
        var notes = new NotesStore(db);
        var t0 = DateTimeOffset.UtcNow.Date.AddHours(5);
        var id = Call(conversations, notes, t0, "standup shuru");
        var second = conversations.AddSegment(new NewSegment(t0.AddMinutes(1), t0.AddMinutes(1).AddSeconds(4), AudioSourceKind.Call, "client call shuru"));
        var third = conversations.AddSegment(new NewSegment(t0.AddMinutes(2), t0.AddMinutes(2).AddSeconds(4), AudioSourceKind.Me, "invoice API timeout"));
        conversations.ToggleHighlight(third.Id);
        conversations.SaveResult(id, "Standup", "", [], "Work", ConversationCategory.Work, ConversationStatus.Processed, []);
        Assert.Equal(id, second.ConversationId);

        Assert.Null(conversations.Split(conversations.Lines(id)[0].Id));         // the first line: nothing would be left
        var newId = conversations.Split(second.Id);

        Assert.NotNull(newId);
        Assert.Equal(["standup shuru"], conversations.Lines(id).Select(l => l.Text));
        Assert.Equal(["client call shuru", "invoice API timeout"], conversations.Lines(newId.Value).Select(l => l.Text));
        var first = conversations.GetConversation(id)!;
        var later = conversations.GetConversation(newId.Value)!;
        Assert.Equal(t0.AddSeconds(4), first.EndedAt);
        Assert.Equal((t0.AddMinutes(1), t0.AddMinutes(2).AddSeconds(4)), (later.StartedAt, later.EndedAt));
        Assert.Equal([ConversationStatus.Ended, ConversationStatus.Ended], [first.Status, later.Status]);
        Assert.Single(conversations.Highlights(id));
        Assert.Equal("invoice API timeout", Assert.Single(conversations.Highlights(newId.Value)).Text);
        Assert.All(notes.ListTodos(null), t => Assert.Equal(id, t.ConversationId));
        Assert.Equal(2, conversations.AwaitingNotes().Count);
        Assert.Null(conversations.Split(9999));

        Assert.True(conversations.Merge(id, newId.Value));                         // and back again
        Assert.Equal(3, conversations.Lines(id).Count);
    }

    [Fact]
    public void Deleting_a_meeting_removes_its_transcript_and_keeps_its_notes_unless_asked()
    {
        using var db = SvaraSaarDatabase.Open(Path.Combine(_dir, "m.db"), "k");
        var conversations = new ConversationStore(db, new ConversationSettings());
        var notes = new NotesStore(db);
        var keep = Call(conversations, notes, DateTimeOffset.UtcNow.AddHours(-5), "pehli call");
        var drop = Call(conversations, notes, DateTimeOffset.UtcNow.AddHours(-2), "doosri call");

        Assert.True(conversations.Delete(keep, withNotes: false));
        Assert.Null(conversations.GetConversation(keep));
        Assert.Empty(conversations.Lines(keep));
        Assert.Single(conversations.Highlights());                               // only the other call's star is left
        Assert.Equal(2, notes.ListTodos(null).Count);                             // its to-do stays, unlinked
        Assert.Contains(notes.ListTodos(null), t => t.ConversationId is null);

        Assert.True(conversations.Delete(drop, withNotes: true));
        Assert.Empty(conversations.Highlights());
        Assert.Null(Assert.Single(notes.ListTodos(null)).ConversationId);         // only the unlinked one from before
        Assert.False(conversations.Delete(drop, withNotes: true));                // already gone
        Assert.Empty(conversations.Search("doosri"));                             // not found by search any more
    }
}
