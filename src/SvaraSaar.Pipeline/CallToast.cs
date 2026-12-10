using System.Globalization;

namespace SvaraSaar.Pipeline;

public enum CallToastAction
{
    /// <summary>Open SvaraSaar (the notification itself was clicked, or a button arrived too late).</summary>
    Open,

    /// <summary>Same as Start notes on the meeting bar.</summary>
    StartNotes,

    /// <summary>Same as Not this meeting on the meeting bar.</summary>
    NotThisMeeting,
}

/// <summary>
/// The buttons on a call notification and what a click may do. A button names the call it was shown for (app process and
/// start time); a click is acted on only while that same call is still waiting for the user's OK, so a late click
/// (the call ended, a new one started, or it was answered on the bar) can never start notes in another call.
/// </summary>
public static class CallToast
{
    /// <summary>The tag of the "take notes?" notification, to withdraw it once the question is answered anywhere.</summary>
    public const string ConsentTag = "svarasaar-consent";

    public const string ActionKey = "action";
    private const string PidKey = "pid";
    private const string SinceKey = "since";

    /// <summary>The arguments of one button (or of the notification body, with <see cref="CallToastAction.Open"/>).</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Arguments(CallToastAction action, SessionNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        return
        [
            new(ActionKey, Name(action)),
            new(PidKey, notice.ProcessId.ToString(CultureInfo.InvariantCulture)),
            new(SinceKey, notice.Since.UtcTicks.ToString(CultureInfo.InvariantCulture)),
        ];
    }

    /// <summary>What to do for a click, given the session now. Unknown or stale clicks open SvaraSaar.</summary>
    public static CallToastAction Decide(IReadOnlyDictionary<string, string> args, SessionStatus? now)
    {
        ArgumentNullException.ThrowIfNull(args);
        var action = args.TryGetValue(ActionKey, out var a) ? Parse(a) : CallToastAction.Open;
        if (action == CallToastAction.Open)
        {
            return CallToastAction.Open;
        }

        var sameCall = now is { NeedsConsent: true, Meeting: { } meeting, MeetingSince: { } since } &&
                       args.TryGetValue(PidKey, out var pid) && pid == meeting.ProcessId.ToString(CultureInfo.InvariantCulture) &&
                       args.TryGetValue(SinceKey, out var ticks) && ticks == since.UtcTicks.ToString(CultureInfo.InvariantCulture);
        return sameCall ? action : CallToastAction.Open;
    }

    private static string Name(CallToastAction action) => action switch
    {
        CallToastAction.StartNotes => "start",
        CallToastAction.NotThisMeeting => "decline",
        _ => "open",
    };

    private static CallToastAction Parse(string name) => name switch
    {
        "start" => CallToastAction.StartNotes,
        "decline" => CallToastAction.NotThisMeeting,
        _ => CallToastAction.Open,
    };
}
