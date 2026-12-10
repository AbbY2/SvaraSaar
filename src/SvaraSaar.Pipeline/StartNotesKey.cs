using SvaraSaar.Core;
using SvaraSaar.Core.Meetings;

namespace SvaraSaar.Pipeline;

/// <summary>
/// The Start notes shortcut (Ctrl+Alt+N): yes for the call that is waiting for the user's OK, from any app, without
/// finding the meeting bar or the notification. Found live: both lost calls were lost to a question nobody saw.
/// A call the user had said "Not this meeting" to starts too (they changed their mind); otherwise the press only says
/// why nothing changed. The answer is shown as a notification.
/// </summary>
public static class StartNotesKey
{
    public static (string Title, string Message, bool Start) Outcome(SessionStatus? status)
    {
        var app = status?.Meeting is { } m ? MeetingInsights.AppName(m.AppName) : null;
        return status switch
        {
            { NeedsConsent: true, Meeting: not null } or { Listening: false, Meeting: not null, Reason: ListeningPolicy.DeclinedText } =>
                ($"Taking notes in the {app} call", "Started with your shortcut. Make sure everyone knows notes are being taken.", true),
            { Listening: true } => ("Already taking notes", app is null ? "SvaraSaar is listening." : $"SvaraSaar is taking notes in the {app} call.", false),
            { Meeting: not null } => ($"Not taking notes in the {app} call", $"SvaraSaar is {status.Reason}.", false),
            _ => ("No call is waiting", "The Start notes shortcut works while a call is waiting for your OK.", false),
        };
    }
}
