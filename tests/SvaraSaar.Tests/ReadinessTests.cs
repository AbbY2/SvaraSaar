using SvaraSaar.Core;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.Tests;

public sealed class ReadinessTests
{
    private static readonly DateTime Monday11 = new(2026, 11, 16, 11, 0, 0);

    private static ReadinessFacts AllGood(DateTime? now = null) => new(true, true, 1, now ?? Monday11, 0, null);

    private static SvaraSaarSettings Settings(string language = "", string model = "large-v3-turbo-q5_0", bool ask = true) => new()
    {
        Speech = new SpeechSettings { Language = language, LocalModel = model },
        Consent = new ConsentSettings { AskEachMeeting = ask },
    };

    [Fact]
    public void A_ready_pc_inside_work_hours_has_nothing_to_say()
    {
        Assert.Empty(Readiness.Check(Settings(), AllGood()));
    }

    [Fact]
    public void The_users_14_Nov_setup_shows_its_three_causes_serious_first()
    {
        // Not starting at sign-in, forced Hindi with the small model, and a call nobody said OK to; on Sunday.
        var issues = Readiness.Check(Settings("hi", "small"), AllGood(new DateTime(2026, 11, 15, 11, 0, 0)) with { StartsAtSignIn = false, UnansweredCallsThisWeek = 1 });
        Assert.Equal(["start_at_sign_in", "outside_hours", "forced_hindi", "unanswered"], issues.Select(i => i.Id));
        Assert.Equal(ReadinessFix.StartAtSignIn, issues[0].Fix);
        Assert.Equal(ReadinessFix.DetectLanguage, issues[2].Fix);
        Assert.Equal("1 call this week went unnoted: nobody said OK", issues[3].Title);
        Assert.Contains("09:00–20:00 on Mon–Sat", issues[1].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_blocked_or_missing_microphone_and_a_start_error_are_serious()
    {
        var issues = Readiness.Check(Settings(), AllGood() with { MicAllowedForDesktopApps = false, Microphones = 0, StartError = "Could not download silero_vad" });
        Assert.Equal(["start_error", "mic_blocked", "no_mic"], issues.Select(i => i.Id));
        Assert.All(issues, i => Assert.True(i.Serious));
        Assert.Equal(ReadinessFix.OpenMicPrivacy, issues[1].Fix);
    }

    [Fact]
    public void Unknown_mic_permission_unanswered_calls_without_the_question_and_other_languages_say_nothing()
    {
        Assert.Empty(Readiness.Check(Settings("en", "small", ask: false), AllGood() with { MicAllowedForDesktopApps = null, UnansweredCallsThisWeek = 3 }));
        Assert.Empty(Readiness.Check(Settings("hi", "large-v3-turbo-q5_0"), AllGood()));     // forced Hindi with the large model is fine
    }

    [Fact]
    public void Calls_waiting_for_notes_offer_the_built_in_model_when_Claude_Code_makes_them()
    {
        var withClaude = Readiness.Check(Settings() with { Notes = new NotesSettings { Engine = NotesEngine.Assistant } }, AllGood() with { CallsWaitingForNotes = 2 });
        var item = Assert.Single(withClaude);
        Assert.Equal(("waiting_for_notes", "2 calls are waiting for notes", ReadinessFix.UseBuiltInNotes), (item.Id, item.Title, item.Fix));
        Assert.Contains("svarasaar-process", item.Detail, StringComparison.Ordinal);

        var builtIn = Readiness.Check(Settings() with { Notes = new NotesSettings { Engine = NotesEngine.BuiltIn } }, AllGood() with { CallsWaitingForNotes = 1 });
        Assert.Equal(("1 call is waiting for notes", ReadinessFix.OpenSettings), (builtIn[0].Title, builtIn[0].Fix));
        Assert.Empty(Readiness.Check(Settings(), AllGood() with { CallsWaitingForNotes = 0 }));
    }

    [Fact]
    public void Work_days_read_naturally()
    {
        Assert.Equal("Mon–Fri", Readiness.Days([DayOfWeek.Friday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday]));
        Assert.Equal("every day", Readiness.Days(Enum.GetValues<DayOfWeek>()));
        Assert.Equal("Mon, Wed, Fri", Readiness.Days([DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday]));
        Assert.Equal("no days", Readiness.Days([]));
    }
}
