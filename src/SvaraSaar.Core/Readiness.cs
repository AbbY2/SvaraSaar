using System.Globalization;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.Core;

/// <summary>What one click on an issue does. Each is something the user chooses; nothing changes on its own.</summary>
public enum ReadinessFix
{
    None,

    /// <summary>Turn on "start at sign-in".</summary>
    StartAtSignIn,

    /// <summary>Set the call language to "detect for each piece" (applies at the next start).</summary>
    DetectLanguage,

    /// <summary>Open Windows' microphone privacy page.</summary>
    OpenMicPrivacy,

    /// <summary>Open Windows' notification settings (banners, Do not disturb).</summary>
    OpenNotifications,

    /// <summary>Open SvaraSaar's Settings page.</summary>
    OpenSettings,

    /// <summary>Let SvaraSaar make notes itself with its built-in local model.</summary>
    UseBuiltInNotes,
}

public sealed record ReadinessIssue(string Id, string Title, string Detail, ReadinessFix Fix, string FixLabel, bool Serious);

/// <summary>What the app found out about this PC right now (gathered off the UI thread).</summary>
public sealed record ReadinessFacts(
    bool StartsAtSignIn,
    bool? MicAllowedForDesktopApps,
    int Microphones,
    DateTime LocalNow,
    int UnansweredCallsThisWeek,
    string? StartError,
    int CallsWaitingForNotes = 0);

/// <summary>
/// "Ready for your calls?" on Today: what could make SvaraSaar miss a meeting, most serious first. Each item comes from a
/// call that was really lost: SvaraSaar not running after a restart (start at sign-in off), work hours that ended before
/// the call, forced Hindi turning mixed speech into garbled text, and consent questions nobody saw.
/// </summary>
public static class Readiness
{
    public static IReadOnlyList<ReadinessIssue> Check(SvaraSaarSettings settings, ReadinessFacts facts)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(facts);
        var issues = new List<ReadinessIssue>();
        if (facts.StartError is { Length: > 0 } error)
        {
            issues.Add(new("start_error", "SvaraSaar could not start listening", error, ReadinessFix.OpenSettings, "Open Settings", Serious: true));
        }

        if (facts.MicAllowedForDesktopApps == false)
        {
            issues.Add(new("mic_blocked", "Windows blocks the microphone for desktop apps",
                "Nothing you say is heard. Turn on \"Let desktop apps access your microphone\" in Windows privacy settings.",
                ReadinessFix.OpenMicPrivacy, "Open microphone settings", Serious: true));
        }

        if (facts.Microphones == 0)
        {
            issues.Add(new("no_mic", "No microphone found",
                "Plug in or turn on a microphone (or a headset), then check it in Windows sound settings.", ReadinessFix.None, "", Serious: true));
        }

        if (!facts.StartsAtSignIn)
        {
            issues.Add(new("start_at_sign_in", "SvaraSaar does not start when you sign in",
                "After a restart it is not running, so calls go unnoted until you open it. It starts quietly in the tray.",
                ReadinessFix.StartAtSignIn, "Start at sign-in", Serious: true));
        }

        if (settings.Capture.MeetingAwareOnly && ListeningSchedule.OffReason(settings.Schedule, facts.LocalNow) is { } off)
        {
            var hours = settings.Schedule.WorkHours;
            issues.Add(new("outside_hours", $"A call right now would not be noted: {off}",
                string.Create(CultureInfo.InvariantCulture,
                    $"SvaraSaar listens {hours.Start:HH\\:mm}–{hours.End:HH\\:mm} on {Days(settings.Schedule.WorkDays)}. Change it if you take calls at other times."),
                ReadinessFix.OpenSettings, "Change work hours", Serious: false));
        }

        if (settings.Speech.Language == "hi" && settings.Speech.LocalModel.StartsWith("small", StringComparison.Ordinal))
        {
            issues.Add(new("forced_hindi", "Mixed-language calls may come out garbled",
                "Calls are set to Hindi with the small speech model, which writes English and Gujarati speech as garbled Hindi script. " +
                "Detecting the language for each piece avoids that (applies at the next start).",
                ReadinessFix.DetectLanguage, "Detect the language", Serious: false));
        }

        if (settings.Consent.AskEachMeeting && facts.UnansweredCallsThisWeek > 0)
        {
            var n = facts.UnansweredCallsThisWeek;
            issues.Add(new("unanswered", $"{n} call{(n == 1 ? "" : "s")} this week went unnoted: nobody said OK",
                "The question comes on the meeting bar and as a notification with Start notes. If notification banners are off " +
                "(Do not disturb), it waits silently in the notification centre (Win+N).",
                ReadinessFix.OpenNotifications, "Notification settings", Serious: false));
        }

        if (facts.CallsWaitingForNotes > 0)
        {
            var n = facts.CallsWaitingForNotes;
            var calls = $"{n} call{(n == 1 ? " is" : "s are")} waiting for notes";
            issues.Add(settings.Notes.Engine == NotesEngine.Assistant
                ? new("waiting_for_notes", calls,
                    "Notes are made by Claude Code here: they appear when you run the svarasaar-process skill. SvaraSaar can make them itself, " +
                    "on this PC, with its built-in model (about 1.5 GB, downloaded once; nothing leaves the PC).",
                    ReadinessFix.UseBuiltInNotes, "Make notes on this PC", Serious: false)
                : new("waiting_for_notes", calls,
                    "SvaraSaar has not made their notes yet. On battery it waits for the charger; otherwise check the notes engine in Settings.",
                    ReadinessFix.OpenSettings, "Check notes settings", Serious: false));
        }

        return [.. issues.OrderByDescending(i => i.Serious)];
    }

    /// <summary>"Mon–Fri", "Mon–Sat", "every day", or a list.</summary>
    public static string Days(IReadOnlyCollection<DayOfWeek> days)
    {
        ArgumentNullException.ThrowIfNull(days);
        var order = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
        var on = order.Where(days.Contains).ToList();
        static string Short(DayOfWeek d) => d.ToString()[..3];
        if (on.Count == 7)
        {
            return "every day";
        }

        var start = Array.IndexOf(order, on.FirstOrDefault());
        var run = on.Count > 1 && on.Select((d, i) => Array.IndexOf(order, d) == start + i).All(x => x);
        return on.Count == 0 ? "no days" : run ? $"{Short(on[0])}–{Short(on[^1])}" : string.Join(", ", on.Select(Short));
    }
}
