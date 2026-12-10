using SvaraSaar.Core.Meetings;
using SvaraSaar.Pipeline;

namespace SvaraSaar.Tests;

public sealed class StartNotesKeyTests
{
    private static readonly CallAppUse Brave = new(848, "brave");

    [Fact]
    public void The_shortcut_starts_a_waiting_call_or_one_the_user_said_no_to()
    {
        var waiting = StartNotesKey.Outcome(new SessionStatus(false, "waiting for your OK to take notes", Brave, NeedsConsent: true));
        Assert.Equal(("Taking notes in the Brave call", true), (waiting.Title, waiting.Start));

        var declined = StartNotesKey.Outcome(new SessionStatus(false, ListeningPolicy.DeclinedText, Brave));
        Assert.True(declined.Start);                                                    // changed their mind
    }

    [Fact]
    public void Otherwise_the_shortcut_only_says_why_nothing_changed()
    {
        Assert.Equal(("Already taking notes", false), Pick(StartNotesKey.Outcome(new SessionStatus(true, "listening", Brave))));
        var paused = StartNotesKey.Outcome(new SessionStatus(false, "paused by you", Brave));
        Assert.Equal(("Not taking notes in the Brave call", "SvaraSaar is paused by you.", false), paused);
        Assert.Equal(("No call is waiting", false), Pick(StartNotesKey.Outcome(new SessionStatus(false, "waiting for a call", null))));
        Assert.Equal(("No call is waiting", false), Pick(StartNotesKey.Outcome(null)));

        static (string, bool) Pick((string Title, string Message, bool Start) o) => (o.Title, o.Start);
    }

    [Fact]
    public void The_take_notes_prompt_mentions_the_shortcut_when_there_is_one()
    {
        var notice = new SessionNotice(SessionNoticeKind.ConsentWaiting, "brave", DateTimeOffset.UtcNow, TimeSpan.FromSeconds(30), 848);
        Assert.EndsWith("or press Ctrl+Alt+N to start.", notice.Text(TimeZoneInfo.Utc, "Ctrl+Alt+N").Message, StringComparison.Ordinal);
        Assert.EndsWith("(or open SvaraSaar).", notice.Text(TimeZoneInfo.Utc).Message, StringComparison.Ordinal);
    }
}
