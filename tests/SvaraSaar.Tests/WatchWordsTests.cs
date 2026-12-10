using SvaraSaar.Core.Text;

namespace SvaraSaar.Tests;

public sealed class WatchWordsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Your_name_first_name_and_extra_words_are_watched()
    {
        Assert.Equal(["Abby Shah", "Abby", "deadline", "prod down"], WatchWords.From("Abby Shah", onMyName: true, "deadline, prod down,  "));
        Assert.Equal(["deadline"], WatchWords.From("Abby", onMyName: false, "deadline"));
        Assert.Empty(WatchWords.From("me", onMyName: true, ""));
    }

    [Fact]
    public void Whole_words_match_in_any_case_and_script_but_not_inside_other_words()
    {
        var w = new WatchWords(["Abby", "deadline", "prod down", "एबी"]);
        Assert.Equal("Abby", w.Find("abby, can you check the invoice API?"));
        Assert.Equal("Abby", w.Find("Haan ABBY bhai, kal tak bhej dena"));
        Assert.Null(w.Find("Abbygail will join later"));                     // not inside another name
        Assert.Null(w.Find("Kabby something"));
        Assert.Equal("prod down", w.Find("the prod   down issue again"));     // spaces inside a phrase
        Assert.Equal("एबी", w.Find("एबी, यह देख लेना"));                    // Devanagari
        Assert.Null(w.Find("एबीगेल आएगी"));
        Assert.Equal("deadline", w.Find("What is the deadline?"));
    }

    [Fact]
    public void Each_word_alerts_at_most_once_a_minute()
    {
        var w = new WatchWords(["Abby", "deadline"]);
        Assert.Equal("Abby", w.Alert("Abby, one question", T0));
        Assert.Null(w.Alert("Abby, and another", T0.AddSeconds(20)));       // too soon
        Assert.Equal("deadline", w.Alert("the deadline moved", T0.AddSeconds(25)));   // another word is fine
        Assert.Equal("Abby", w.Alert("Abby?", T0.AddSeconds(61)));
        Assert.Null(w.Alert("nothing here", T0.AddMinutes(5)));
    }
}
