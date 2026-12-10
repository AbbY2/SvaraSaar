using SvaraSaar.Core.Meetings;
using SvaraSaar.Pipeline;

namespace SvaraSaar.Tests;

public sealed class SoundCheckTests
{
    private static SoundCheckResult Result(float peak, double speech, params SoundCheckPiece[] pieces) =>
        new(6, speech, peak, pieces, "local:large-v3-turbo-q5_0", TimeSpan.FromSeconds(2));

    [Fact]
    public void A_muted_microphone_is_silent_whatever_whisper_wrote()
    {
        var r = Result(0.004f, 3, new SoundCheckPiece("Thank you.", "en", -0.2));
        Assert.Equal(SoundVerdict.Silent, r.Verdict);
        Assert.Contains("muted", SoundCheck.Advice(r, ""), StringComparison.Ordinal);
    }

    [Fact]
    public void Sound_without_speech_and_empty_text_is_no_speech()
    {
        Assert.Equal(SoundVerdict.NoSpeech, Result(0.3f, 0.2).Verdict);
        Assert.Equal(SoundVerdict.NoSpeech, Result(0.3f, 2, new SoundCheckPiece("  ", "hi", -0.3)).Verdict);
    }

    [Fact]
    public void Unsure_text_suggests_language_detection_when_a_language_is_forced()
    {
        // The 12 Nov call: forced Hindi, small model, mean log-prob around -1.2 on garbled Devanagari.
        var r = Result(0.4f, 4, new SoundCheckPiece("विज़रिए बवगर्ट बवगर्ट", "hi", -1.3), new SoundCheckPiece("अके", "hi", -0.9));
        Assert.Equal(SoundVerdict.Unclear, r.Verdict);
        Assert.Contains("Mixed: detect for each piece", SoundCheck.Advice(r, "hi"), StringComparison.Ordinal);
        Assert.DoesNotContain("Mixed", SoundCheck.Advice(r, ""), StringComparison.Ordinal);
    }

    [Fact]
    public void A_forced_language_that_detection_disagrees_with_is_flagged_even_when_whisper_is_sure()
    {
        // Live sound check, 14 Nov: forced Hindi wrote an English sentence as sure-looking Devanagari.
        var r = Result(0.5f, 5, new SoundCheckPiece("लिज़न्द श्पिक्ष नहीं श्पिक्ष बागा रचाज़।", "hi", -0.4)) with
        {
            CallLanguage = "hi",
            Detected = [new SoundCheckPiece("Please share the release notes before the client call at 4.", "en", -0.2)],
        };
        Assert.Equal(SoundVerdict.WrongLanguage, r.Verdict);
        Assert.Equal("en", r.DetectedLanguage);
        var advice = SoundCheck.Advice(r, r.CallLanguage);
        Assert.Contains("set to Hindi, but this sounded like English", advice, StringComparison.Ordinal);
        Assert.Contains("Please share the release notes", advice, StringComparison.Ordinal);

        Assert.Equal(SoundVerdict.Good, (r with { Detected = [new SoundCheckPiece("aaj ka kaam", "hi", -0.3)] }).Verdict);   // same language
        Assert.Equal(SoundVerdict.Good, (r with { CallLanguage = "" }).Verdict);                                           // detection already on
    }

    [Fact]
    public void Confidence_is_weighted_by_text_length_and_clear_speech_is_good()
    {
        var r = Result(0.5f, 4, new SoundCheckPiece("Please share the release notes before the client call", "en", -0.3), new SoundCheckPiece("hmm", "en", -1.8));
        Assert.True(r.Confidence > SoundCheck.UnsureLogProb);
        Assert.Equal(SoundVerdict.Good, r.Verdict);
        Assert.Equal(["en"], r.Languages);
        Assert.Equal("Please share the release notes before the client call hmm", r.Text);
        Assert.Contains("6 s recorded, 4 s of speech", SoundCheck.Summary(r), StringComparison.Ordinal);
        Assert.Contains("language en", SoundCheck.Summary(r), StringComparison.Ordinal);
    }

    [Fact]
    public void Peak_is_the_loudest_sample_either_way()
    {
        Assert.Equal(0.7f, SoundCheck.Peak([0.1f, -0.7f, 0.2f]));
        Assert.Equal(0f, SoundCheck.Peak([]));
    }

    [Fact]
    public void Mic_report_names_the_call_unknown_mic_apps_and_the_session_state()
    {
        var seen = SoundCheck.Describe(new MicApps([new CallAppUse(2752, "zen")], ["obs64"]), "waiting for your OK to take notes");
        Assert.Contains("zen is using the microphone", seen, StringComparison.Ordinal);
        Assert.Contains("not on the call-app list: obs64", seen, StringComparison.Ordinal);
        Assert.Contains("Right now SvaraSaar is: waiting for your OK to take notes.", seen, StringComparison.Ordinal);

        var none = SoundCheck.Describe(new MicApps([], []), "outside work hours");
        Assert.Contains("No call app is using the microphone", none, StringComparison.Ordinal);
        Assert.DoesNotContain("call-app list", none, StringComparison.Ordinal);
    }
}
