using SvaraSaar.Core;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Tests;

public sealed class WeeklyReviewTests
{
    private static readonly DateOnly Thursday = new(2026, 12, 10);

    [Fact]
    public void The_week_starts_on_monday()
    {
        Assert.Equal(new DateOnly(2026, 12, 7), WeeklyReview.Monday(Thursday));
        Assert.Equal(new DateOnly(2026, 12, 7), WeeklyReview.Monday(new DateOnly(2026, 12, 7)));
        Assert.Equal(new DateOnly(2026, 12, 7), WeeklyReview.Monday(new DateOnly(2026, 12, 13)));   // Sunday
    }

    [Fact]
    public void The_review_has_calls_done_decisions_moments_open_and_waiting()
    {
        var mon = new DateOnly(2026, 12, 7);
        var t = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);
        Conversation[] calls =
        [
            new(1, mon, t, t.AddMinutes(45), ConversationStatus.Processed, "Sprint planning", Category: ConversationCategory.Work),
            new(2, mon.AddDays(2), t.AddDays(2), t.AddDays(2).AddMinutes(30), ConversationStatus.Ended),
            new(3, mon.AddDays(2), t.AddDays(2), t.AddDays(2).AddMinutes(10), ConversationStatus.Processed, "Lunch", Category: ConversationCategory.SmallTalk),
        ];
        Todo[] done = [new(5, mon, "Fix the login captcha", "", TodoKind.Other, "none", "me", null, "Work", TodoStatus.Done)];
        Note[] decisions = [new(9, mon, NoteType.Decision, "Deploy on Monday after UAT", "{}", "Work")];
        WeekMoment[] moments = [new(mon.AddDays(2), "Priya", "Release notes before the client call")];
        Todo[] open =
        [
            new(6, mon, "Send the invoice fix to QA", "", TodoKind.Other, "P0", "me", Thursday.AddDays(-1), "Work", TodoStatus.Open),
            new(7, mon.AddDays(1), "Client update", "", TodoKind.Other, "none", "Priya", null, "Work", TodoStatus.Open),
        ];

        Assert.Equal("""
            My week: Mon 7 Dec – Thu 10 Dec

            Calls (2, 1 h 15 min)
            • Mon: Sprint planning
            • Wed: (no notes yet)

            Done (1)
            • Fix the login captcha

            Decisions (1)
            • Deploy on Monday after UAT

            Key moments (1)
            • Wed, Priya: Release notes before the client call

            Still open for me (1)
            • Send the invoice fix to QA (P0, overdue)

            Waiting on others (1)
            • Priya: Client update (since Tue 8 Dec)
            """.ReplaceLineEndings(), WeeklyReview.Build(Thursday, calls, done, decisions, moments, open).ReplaceLineEndings());
    }

    [Fact]
    public void A_quiet_week_reads_well_without_key_moments()
    {
        var review = WeeklyReview.Build(Thursday, [], [], [], [], []);
        Assert.Contains("Calls (0)\n• No calls noted", review.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.DoesNotContain("Key moments", review, StringComparison.Ordinal);
        Assert.EndsWith("Waiting on others (0)\n• Nothing", review.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }
}
