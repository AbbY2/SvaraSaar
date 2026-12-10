using SvaraSaar.Core;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Tests;

public sealed class FollowUpTests
{
    private static readonly DateOnly Today = new(2026, 12, 10);

    private static Todo Waiting(string title, string owner = "Priya Shah", DateOnly? due = null) =>
        new(1, new DateOnly(2026, 11, 26), title, "", TodoKind.FollowUp, "none", owner, due, "Work", TodoStatus.Open);

    private static readonly Conversation Call =
        new(7, new DateOnly(2026, 11, 26), default, default, ConversationStatus.Processed, "Client update and release notes");

    [Fact]
    public void An_overdue_task_from_a_call_names_the_call_and_asks_where_it_stands()
    {
        Assert.Equal(
            "Hi Priya, a quick check on “Send the client update” from our call on Thu 26 Nov (Client update and release notes). " +
            "It was due Mon 30 Nov, so could you share where it stands?\n\nThanks,\nAbby",
            FollowUpDraft.Build(Waiting("Send the client update.", due: new DateOnly(2026, 11, 30)), Call, "Abby", Today));
    }

    [Fact]
    public void Without_a_call_or_due_date_it_asks_for_an_update_and_keeps_names_and_acronyms()
    {
        Assert.Equal("Hi Ravi, a quick check on “API docs for the invoice service” (we spoke about it on Thu 26 Nov). Is there any update? Thanks!",
            FollowUpDraft.Build(Waiting("API docs for the invoice service", "Ravi"), null, "me", Today));
        Assert.Contains("It is due today; is it on track?", FollowUpDraft.Build(Waiting("Review", due: Today), null, "Abby", Today), StringComparison.Ordinal);
        Assert.Contains("It is due Fri 18 Dec; is it on track?", FollowUpDraft.Build(Waiting("Review", due: new DateOnly(2026, 12, 18)), null, "Abby", Today), StringComparison.Ordinal);
    }
}
