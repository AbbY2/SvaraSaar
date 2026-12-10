using SvaraSaar.Core;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Tests;

public sealed class StandupTests
{
    private static readonly DayOfWeek[] MonToFri = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];
    private static readonly DateOnly Monday = new(2026, 11, 30);

    private static Todo Todo(long id, string title, string owner = "me", string priority = "none", DateOnly? due = null,
        TodoStatus status = TodoStatus.Open, DateOnly? day = null) =>
        new(id, day ?? Monday.AddDays(-5), title, "", TodoKind.Other, priority, owner, due, "Work", status);

    [Fact]
    public void Monday_looks_back_to_the_last_work_day()
    {
        Assert.Equal(new DateOnly(2026, 11, 27), StandupDraft.PreviousWorkDay(Monday, MonToFri));                     // Friday
        Assert.Equal(new DateOnly(2026, 11, 28), StandupDraft.PreviousWorkDay(Monday, [.. MonToFri, DayOfWeek.Saturday]));
        Assert.Equal(Monday.AddDays(-1), StandupDraft.PreviousWorkDay(Monday, []));
        Assert.Equal(Monday, StandupDraft.PreviousWorkDay(Monday.AddDays(1), MonToFri));                                // Tuesday: Monday
    }

    [Fact]
    public void The_draft_has_yesterday_today_and_blockers_in_the_usual_order()
    {
        var friday = new DateOnly(2026, 11, 27);
        Todo[] done = [Todo(1, "Fix the lead import duplicate check", status: TodoStatus.Done), Todo(2, "Review Ravi's merge request", owner: "Ravi", status: TodoStatus.Done)];
        Conversation[] calls =
        [
            new(10, friday, default, default, ConversationStatus.Processed, "Invoice API sync", Category: ConversationCategory.Work),
            new(11, friday, default, default, ConversationStatus.Processed, "Lunch plans", Category: ConversationCategory.SmallTalk),
        ];
        Todo[] open =
        [
            Todo(3, "Upgrade Angular", priority: "P2", due: Monday.AddDays(4)),
            Todo(4, "Send the invoice API fix to QA", priority: "P0", due: Monday),
            Todo(5, "Clear the server disk", due: Monday.AddDays(-3)),
            Todo(6, "Client update", owner: "Priya", day: new DateOnly(2026, 11, 24)),
        ];

        var draft = StandupDraft.Build(Monday, friday, done, calls, open);

        Assert.Equal("""
            Friday (Fri 27 Nov)
            • Fix the lead import duplicate check
            • Calls: Invoice API sync

            Today
            • Send the invoice API fix to QA (P0, due today)
            • Clear the server disk (overdue since Fri 27 Nov)
            • Upgrade Angular (P2, due Fri 4 Dec)

            Blockers
            • Waiting on Priya: Client update (since Tue 24 Nov)
            """.ReplaceLineEndings(), draft.ReplaceLineEndings());
    }

    [Fact]
    public void An_empty_day_still_reads_well_and_long_lists_are_cut()
    {
        var draft = StandupDraft.Build(Monday, Monday.AddDays(-1), [], [], []);
        Assert.Contains("Yesterday (Sun 29 Nov)", draft, StringComparison.Ordinal);
        Assert.Contains("• Nothing marked done", draft, StringComparison.Ordinal);
        Assert.Contains("• No open to-dos", draft, StringComparison.Ordinal);
        Assert.EndsWith("Blockers\n• None", draft.ReplaceLineEndings("\n"), StringComparison.Ordinal);

        var many = Enumerable.Range(1, 9).Select(i => Todo(i, $"Task {i}")).ToList();
        var cut = StandupDraft.Build(Monday, Monday.AddDays(-1), [], [], many);
        Assert.Contains("• Task 6", cut, StringComparison.Ordinal);
        Assert.DoesNotContain("• Task 7", cut, StringComparison.Ordinal);
        Assert.Contains("• and 3 more", cut, StringComparison.Ordinal);
    }
}
