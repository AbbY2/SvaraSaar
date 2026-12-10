using SvaraSaar.Core.Text;

namespace SvaraSaar.Tests;

public class ScoringTests
{
    [Fact]
    public void Wer_counts_substitutions_insertions_and_deletions()
    {
        Assert.Equal(0, SpeechScoring.WordErrorRate("deploy to QA today", "Deploy to QA, today."));
        Assert.Equal(0.25, SpeechScoring.WordErrorRate("deploy to QA today", "deploy to UAT today"));
        Assert.Equal(0.5, SpeechScoring.WordErrorRate("deploy to QA today", "deploy today"));
        Assert.Equal(0.25, SpeechScoring.WordErrorRate("deploy to QA today", "please deploy to QA today"));
        Assert.Equal(0, SpeechScoring.WordErrorRate("ये P0 bug है", "ये P0 bug है।"));
    }

    [Fact]
    public void Keyword_recall_matches_whole_words_and_phrases()
    {
        var (found, total) = SpeechScoring.KeywordRecall(["P0", "QA", "merge request", "deploy"], "ye p0 bug hai, QA pe merge request daal do");
        Assert.Equal((3, 4), (found, total));
        Assert.Equal((0, 1), SpeechScoring.KeywordRecall(["QA"], "QAByte tomorrow"));
    }

    [Fact]
    public void Foreign_script_share_flags_drift_into_other_scripts()
    {
        Assert.Equal(0, SpeechScoring.ForeignScriptShare("Lead import में duplicate"));
        Assert.True(SpeechScoring.ForeignScriptShare("év預ана is creating") > 0.2);
    }
}
