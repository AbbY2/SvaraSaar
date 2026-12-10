using SvaraSaar.Core.Text;

namespace SvaraSaar.Tests;

public sealed class QuickTodoTests
{
    // Saturday 14 Nov 2026, 18:10 India time.
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 18, 10, 0, TimeSpan.FromHours(5.5));
    private static readonly TimeSpan Ist = TimeSpan.FromHours(5.5);

    private static QuickTodoResult P(string s) => QuickTodo.Parse(s, Now);

    [Fact]
    public void Hinglish_day_and_time_set_a_reminder_and_leave_a_clean_title()
    {
        var r = P("Send the payment key to Ravi kal 10 baje");
        Assert.Equal("Send the payment key to Ravi", r.Title);
        Assert.Equal(new DateOnly(2026, 11, 15), r.Due);
        Assert.Equal(new DateTimeOffset(2026, 11, 15, 10, 0, 0, Ist), r.RemindAt);
        Assert.Equal("me", r.Owner);
    }

    [Theory]
    [InlineData("Review the PR friday", "Review the PR", 2026, 11, 20)]
    [InlineData("Review the PR by Friday", "Review the PR", 2026, 11, 20)]
    [InlineData("Logs ki cleanup shukravar tak", "Logs ki cleanup", 2026, 11, 20)]
    [InlineData("UAT sign-off parso", "UAT sign-off", 2026, 11, 16)]
    [InlineData("Send build to QA tomorrow", "Send build to QA", 2026, 11, 15)]
    [InlineData("Close the sprint today", "Close the sprint", 2026, 11, 14)]
    [InlineData("Plan the release next week", "Plan the release", 2026, 11, 16)]
    [InlineData("Renew the SSL cert on 3 Dec", "Renew the SSL cert", 2026, 12, 3)]
    [InlineData("Renew the SSL cert Dec 3rd", "Renew the SSL cert", 2026, 12, 3)]
    [InlineData("Pay the invoice 20/11", "Pay the invoice", 2026, 11, 20)]
    [InlineData("File GST 5 Jan", "File GST", 2027, 1, 5)]
    [InlineData("Update docs in 3 days", "Update docs", 2026, 11, 17)]
    [InlineData("Saturday wala demo saturday", "Saturday wala demo", 2026, 11, 14)]
    public void Days_set_the_due_date_only(string line, string title, int y, int m, int d)
    {
        var r = P(line);
        Assert.Equal(title, r.Title);
        Assert.Equal(new DateOnly(y, m, d), r.Due);
        Assert.Null(r.RemindAt);
    }

    [Theory]
    [InlineData("Call Meera at 5pm monday", 2026, 11, 16, 17, 0)]
    [InlineData("Standup notes 9:30 am tomorrow", 2026, 11, 15, 9, 30)]
    [InlineData("Deploy tonight", 2026, 11, 14, 20, 0)]
    [InlineData("Check the server subah", 2026, 11, 15, 9, 30)]           // morning already past today: tomorrow
    [InlineData("Ping Ravi 4 baje kal", 2026, 11, 15, 16, 0)]             // "4 baje" at work is 4 pm
    [InlineData("Book the room 21:15", 2026, 11, 14, 21, 15)]
    public void A_time_sets_a_reminder_on_that_day(string line, int y, int mo, int d, int h, int mi)
    {
        var r = P(line);
        Assert.Equal(new DateTimeOffset(y, mo, d, h, mi, 0, Ist), r.RemindAt);
        Assert.Equal(new DateOnly(y, mo, d), r.Due);
    }

    [Fact]
    public void In_hours_or_minutes_is_counted_from_now()
    {
        Assert.Equal(Now.AddHours(2), P("Call Meera in 2 hours").RemindAt);
        Assert.Equal(Now.AddMinutes(30), P("Follow up in 30 min").RemindAt);
        Assert.Equal(Now.AddHours(1), P("Reply to Ravi 1 ghante mein").RemindAt);
        Assert.Equal("Call Meera", P("Call Meera in 2 hours").Title);
    }

    [Fact]
    public void Person_and_priority_are_read_and_removed()
    {
        var r = P("@Priya clean the server logs monday P1");
        Assert.Equal(("Clean the server logs", "Priya", "P1"), (r.Title, r.Owner, r.Priority));
        Assert.Equal("P0-1", P("Hotfix p0-1").Priority);
        Assert.Equal("due Mon 16 Nov · waiting on Priya · P1", r.Describe());
    }

    [Fact]
    public void Plain_text_stays_as_typed()
    {
        var r = P("Read the onboarding guide");
        Assert.Equal(("Read the onboarding guide", (DateOnly?)null, (DateTimeOffset?)null, "me"), (r.Title, r.Due, r.RemindAt, r.Owner));
        Assert.StartsWith("no date", r.Describe(), StringComparison.Ordinal);
        Assert.Equal("tomorrow", P("tomorrow").Title);                         // nothing left: keep what was typed
        Assert.Null(P("Fix 404 on the login page").Due);                      // numbers that are not dates stay
        Assert.Equal("Fix 404 on the login page", P("Fix 404 on the login page").Title);
    }
}
