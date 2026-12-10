using SvaraSaar.Core;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Tests;

public sealed class NextAgendaTests
{
    private static readonly DateOnly Today = new(2026, 12, 10);
    private static readonly Conversation Meeting = new(7, new DateOnly(2026, 12, 7), default, default, ConversationStatus.Processed, "Sprint planning");

    [Fact]
    public void The_agenda_lists_actions_questions_decisions_and_moments_in_order()
    {
        Note[] notes =
        [
            new(1, Meeting.LocalDay, NoteType.Question, "Payment gateway key", """{"question":"Where is the test key for the payment gateway?","waiting_on":"Rahul"}""", "Work"),
            new(2, Meeting.LocalDay, NoteType.Decision, "Deploy on Monday after UAT", "{}", "Work"),
            new(3, Meeting.LocalDay, NoteType.Info, "Angular 18 is out", "{}", "Work"),
        ];
        Todo[] todos =
        [
            new(10, Meeting.LocalDay, "Upgrade Angular", "", TodoKind.Other, "P2", "me", new DateOnly(2026, 12, 18), "Work", TodoStatus.Open),
            new(11, Meeting.LocalDay, "Send the client update", "", TodoKind.Other, "none", "Priya", new DateOnly(2026, 12, 8), "Work", TodoStatus.Open),
            new(12, Meeting.LocalDay, "Fix the login captcha", "", TodoKind.Other, "none", "me", null, "Work", TodoStatus.Done),
        ];

        var agenda = NextAgenda.Build(Meeting, ["Abby", "Priya", "Ravi"], notes, todos, ["Wed 10:04 Priya: release notes before the client call"], "Abby", Today);

        Assert.Equal("""
            Agenda: follow-up to Sprint planning (Mon 7 Dec)
            With: Priya, Ravi

            1. Status of action items
               • Send the client update (Priya, was due Tue 8 Dec)
               • Upgrade Angular (Abby, due Fri 18 Dec)

            2. Open questions
               • Where is the test key for the payment gateway? (waiting on Rahul)

            3. Decisions to confirm
               • Deploy on Monday after UAT

            4. Key moments to come back to
               • Wed 10:04 Priya: release notes before the client call

            5. Anything else
            """.ReplaceLineEndings(), agenda.ReplaceLineEndings());
    }

    [Fact]
    public void An_empty_meeting_still_gives_a_short_agenda()
    {
        var agenda = NextAgenda.Build(Meeting with { Title = null }, [], [], [], [], "me", Today);
        Assert.Equal("Agenda: follow-up to our last meeting (Mon 7 Dec)\n\n1. Anything else", agenda.ReplaceLineEndings("\n"));
    }
}
