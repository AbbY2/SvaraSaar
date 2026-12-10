using SvaraSaar.Audio;
using SvaraSaar.Core;

namespace SvaraSaar.App;

/// <summary>"Ready for your calls?" on Today: the facts behind it, and the fixes the user can choose.</summary>
public sealed partial class AppHost
{
    /// <summary>What could make SvaraSaar miss a meeting right now. Reads the registry and audio devices: call off the UI thread.</summary>
    public IReadOnlyList<ReadinessIssue> CheckReadiness(bool startsAtSignIn)
    {
        int microphones;
        try
        {
            microphones = AudioCatalog.Microphones().Count;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            microphones = -1;       // cannot tell: say nothing about it
        }

        var unanswered = Events.Recent(50, "meeting_unanswered", DateTimeOffset.UtcNow.AddDays(-7)).Count;
        return Readiness.Check(Settings, new ReadinessFacts(startsAtSignIn, MicPrivacy.AllowedForDesktopApps(), microphones, DateTime.Now, unanswered, StartError,
            CallsWaitingForNotes()));
    }

    /// <summary>"Detect the language": calls are written in the language Whisper hears for each piece, from the next start.</summary>
    public void UseLanguageDetection()
    {
        SaveSettings(Settings with { Speech = Settings.Speech with { Language = "" } });
        Events.Log("settings_changed", "call language: detect for each piece (from Today)");
    }

    /// <summary>Remember that SvaraSaar starts at sign-in (the switch in Settings shows it).</summary>
    public void RememberStartAtSignIn()
    {
        SaveSettings(Settings with { Startup = Settings.Startup with { StartAtLogin = true } });
        Events.Log("settings_changed", "start at sign-in: on (from Today)");
    }
}
