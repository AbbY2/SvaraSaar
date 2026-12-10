using SvaraSaar.Core.Meetings;
using SvaraSaar.Pipeline;

namespace SvaraSaar.Tests;

public sealed class CallToastTests
{
    private static readonly DateTimeOffset Since = new(2026, 11, 15, 5, 31, 44, TimeSpan.Zero);
    private static readonly SessionNotice Waiting = new(SessionNoticeKind.ConsentWaiting, "brave", Since, TimeSpan.FromSeconds(30), 848);

    private static Dictionary<string, string> Click(CallToastAction action) => CallToast.Arguments(action, Waiting).ToDictionary();

    private static SessionStatus Asking(uint pid = 848, DateTimeOffset? since = null) =>
        new(false, "waiting for your OK to take notes", new CallAppUse(pid, "brave"), NeedsConsent: true, MeetingSince: since ?? Since);

    [Fact]
    public void Buttons_act_while_the_same_call_still_waits()
    {
        Assert.Equal(CallToastAction.StartNotes, CallToast.Decide(Click(CallToastAction.StartNotes), Asking()));
        Assert.Equal(CallToastAction.NotThisMeeting, CallToast.Decide(Click(CallToastAction.NotThisMeeting), Asking()));
    }

    [Fact]
    public void A_late_click_only_opens_the_app()
    {
        var start = Click(CallToastAction.StartNotes);
        Assert.Equal(CallToastAction.Open, CallToast.Decide(start, null));                                       // not running a session
        Assert.Equal(CallToastAction.Open, CallToast.Decide(start, Asking() with { NeedsConsent = false }));     // answered on the bar
        Assert.Equal(CallToastAction.Open, CallToast.Decide(start, Asking(pid: 9)));                             // another app's call
        Assert.Equal(CallToastAction.Open, CallToast.Decide(start, Asking(since: Since.AddMinutes(5))));         // a later call, same app
        Assert.Equal(CallToastAction.Open, CallToast.Decide(start, new SessionStatus(false, "waiting for a call", null)));
    }

    [Fact]
    public void The_body_and_unknown_arguments_open_the_app()
    {
        Assert.Equal(CallToastAction.Open, CallToast.Decide(Click(CallToastAction.Open), Asking()));
        Assert.Equal(CallToastAction.Open, CallToast.Decide(new Dictionary<string, string> { ["action"] = "erase" }, Asking()));
        Assert.Equal(CallToastAction.Open, CallToast.Decide(new Dictionary<string, string>(), Asking()));
        var noCall = Click(CallToastAction.StartNotes);
        noCall.Remove("since");
        Assert.Equal(CallToastAction.Open, CallToast.Decide(noCall, Asking()));
    }
}
