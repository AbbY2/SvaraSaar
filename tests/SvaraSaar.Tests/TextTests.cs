using SvaraSaar.Core.Text;

namespace SvaraSaar.Tests;

public class TextTests
{
    // Reference values from Python: difflib.SequenceMatcher(None, a, b).ratio()
    [Theory]
    [InlineData("abcd", "bcde", 0.75)]
    [InlineData("lead import duplicate", "lead import duplicates", 0.9767441860465116)]
    [InlineData("", "", 1.0)]
    [InlineData("abc", "", 0.0)]
    [InlineData("qabxcd", "abycdf", 0.6666666666666666)]
    public void SequenceRatio_matches_difflib(string a, string b, double expected) =>
        Assert.Equal(expected, SequenceRatio.Ratio(a, b), 10);

    [Fact]
    public void Normalize_keeps_devanagari_words_whole()
    {
        Assert.Equal("डेटा नहीं आ रहा", TextMatching.Normalize("डेटा नहीं आ रहा!"));
        Assert.Equal("ये p0 bug है", TextMatching.Normalize("ये P0 bug है।"));
        Assert.Equal("p0 1 qa pe daal dena", TextMatching.Normalize("P0-1, QA pe daal dena."));
    }

    [Fact]
    public void Similar_uses_word_overlap_for_reordered_titles()
    {
        Assert.True(TextMatching.Similar("Orders screen back button duplicate", "Duplicate back button on orders screen") >= 0.75);
        Assert.True(TextMatching.Similar("Lead import duplicate leads", "Invoice API timeout") < 0.5);
    }

    [Fact]
    public void QuoteFound_accepts_small_speech_to_text_differences()
    {
        const string transcript = "[11:02:10 Meera (call)] lead import mein duplicate check nahi ho raha, same email se do lead ban rahe hain";
        Assert.True(TextMatching.QuoteFound("duplicate check nahi ho raha", transcript));
        Assert.True(TextMatching.QuoteFound("duplicate check nahin ho raha", transcript));
        Assert.False(TextMatching.QuoteFound("invoice API is timing out", transcript));
        Assert.False(TextMatching.QuoteFound("", transcript));
    }

    [Theory]
    [InlineData("Thank you for watching.", "")]
    [InlineData("  ok ok ok ok  ", "ok")]
    [InlineData("[Music]", "")]
    [InlineData("deploy kal tak kar dena", "deploy kal tak kar dena")]
    public void TranscriptCleaner_drops_junk_and_loops(string input, string expected) =>
        Assert.Equal(expected, TranscriptCleaner.Clean(input));
}
