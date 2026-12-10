using SvaraSaar.Core;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Tests;

public sealed class NotesReadyTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 12, 0, 0, TimeSpan.FromHours(5.5));

    private static Conversation Call(long id, ConversationStatus status, double hoursAgo, ConversationCategory? category = ConversationCategory.Work,
        string? title = "Invoice API sync", string? summary = null) =>
        new(id, DateOnly.FromDateTime(Now.Date), Now.AddHours(-hoursAgo - 0.5), Now.AddHours(-hoursAgo), status, title, summary, Category: category);

    [Fact]
    public void A_recent_processed_work_call_is_due_once()
    {
        var told = new HashSet<long>();
        Assert.True(NotesReady.Due(Call(1, ConversationStatus.Processed, 0.2), Now, told));
        told.Add(1);
        Assert.False(NotesReady.Due(Call(1, ConversationStatus.Processed, 0.2), Now, told));
        Assert.False(NotesReady.Due(Call(2, ConversationStatus.Ended, 0.2), Now, told));                                     // not processed yet
        Assert.False(NotesReady.Due(Call(3, ConversationStatus.Processed, 30), Now, told));                                  // old: processed in bulk
        Assert.False(NotesReady.Due(Call(4, ConversationStatus.Processed, 0.2, ConversationCategory.SmallTalk), Now, told)); // small talk
    }

    [Fact]
    public void The_message_says_what_came_out_and_whose_to_dos_they_are()
    {
        var c = Call(1, ConversationStatus.Processed, 0.2, summary: "Priya sends the client update by evening; the index fix goes to QA.");
        var (title, message) = NotesReady.Text(c, myTodos: 1, theirTodos: 2, decisions: 2, otherNotes: 1);
        Assert.Equal("Notes ready: Invoice API sync", title);
        Assert.Equal("3 to-dos (1 yours), 2 decisions, 1 note. Priya sends the client update by evening; the index fix goes to QA.", message);

        Assert.Equal("1 to-do (yours).", NotesReady.Text(c with { Summary = null }, 1, 0, 0, 0).Message);
        Assert.Equal("2 to-dos (others').", NotesReady.Text(c with { Summary = null }, 0, 2, 0, 0).Message);
        Assert.Equal("No to-dos or decisions in this one.", NotesReady.Text(c with { Summary = null }, 0, 0, 0, 0).Message);
        Assert.Equal("Notes ready: your call", NotesReady.Text(c with { Title = null }, 0, 0, 0, 0).Title);
        Assert.EndsWith("…", NotesReady.Text(c with { Summary = new string('x', 300) }, 0, 0, 0, 0).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Calls_waiting_for_notes_count_after_an_hour_for_two_weeks()
    {
        Conversation[] calls =
        [
            Call(1, ConversationStatus.Open, 2), Call(2, ConversationStatus.Ended, 30), Call(3, ConversationStatus.Ended, 0.5),
            Call(4, ConversationStatus.Processed, 5), Call(5, ConversationStatus.Error, 5), Call(6, ConversationStatus.Open, 24 * 20),
        ];
        Assert.Equal(2, NotesReady.Waiting(calls, Now));
    }
}
