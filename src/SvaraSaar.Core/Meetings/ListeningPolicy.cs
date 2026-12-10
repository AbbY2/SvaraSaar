namespace SvaraSaar.Core.Meetings;

/// <summary>Everything that can keep listening off. Listening runs only when none is set.</summary>
[Flags]
public enum PauseReasons
{
    None = 0,
    Private = 1,
    Manual = 2,
    Asleep = 4,
    Locked = 8,
    Schedule = 16,
    NoMeeting = 32,

    /// <summary>A meeting started and the user has not yet said everyone is OK with notes.</summary>
    AwaitingConsent = 64,

    /// <summary>The user chose not to take notes in this meeting.</summary>
    MeetingDeclined = 128,
}

/// <summary>Combines the pause reasons and says why listening is off, most important reason first.</summary>
public sealed class ListeningPolicy
{
    /// <summary>The reason shown after "Not this meeting" (the Start notes shortcut can still change it).</summary>
    public const string DeclinedText = "not taking notes in this meeting";

    private static readonly (PauseReasons Reason, string Text)[] Order =
    [
        (PauseReasons.Private, "private mode"),
        (PauseReasons.Manual, "paused by you"),
        (PauseReasons.Asleep, "PC asleep"),
        (PauseReasons.Locked, "screen locked"),
        (PauseReasons.Schedule, "outside work hours"),
        (PauseReasons.NoMeeting, "waiting for a call"),
        (PauseReasons.MeetingDeclined, DeclinedText),
        (PauseReasons.AwaitingConsent, "waiting for your OK to take notes"),
    ];

    public PauseReasons Reasons { get; private set; }

    /// <summary>Extra detail for the schedule reason ("lunch break").</summary>
    public string? ScheduleText { get; private set; }

    public bool ShouldListen => Reasons == PauseReasons.None;

    /// <summary>True when only the user's OK is missing: the moment to ask for consent.</summary>
    public bool NeedsConsent => Reasons == PauseReasons.AwaitingConsent;

    /// <summary>Set or clear one reason. Returns true when <see cref="ShouldListen"/> changed.</summary>
    public bool Set(PauseReasons reason, bool on)
    {
        var before = ShouldListen;
        Reasons = on ? Reasons | reason : Reasons & ~reason;
        return before != ShouldListen;
    }

    /// <summary>Apply a schedule check (null = inside work hours). Returns true when listening changed.</summary>
    public bool SetSchedule(string? offReason)
    {
        ScheduleText = offReason;
        return Set(PauseReasons.Schedule, offReason is not null);
    }

    /// <summary>"listening", or the most important reason it is off.</summary>
    public string Describe()
    {
        foreach (var (reason, text) in Order)
        {
            if (Reasons.HasFlag(reason))
            {
                return reason == PauseReasons.Schedule && ScheduleText is not null ? ScheduleText : text;
            }
        }

        return "listening";
    }
}
