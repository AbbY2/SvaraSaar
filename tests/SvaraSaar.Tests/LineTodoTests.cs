using SvaraSaar.Core.Model;
using SvaraSaar.Core.Text;

namespace SvaraSaar.Tests;

public sealed class LineTodoTests
{
    private static readonly DateOnly Fri = new(2026, 11, 13);

    [Fact]
    public void A_line_addressed_to_someone_is_their_to_do_without_the_name()
    {
        var d = LineTodo.Draft("Priya, client ko aaj shaam tak update bhej dena.", "Abby", fromMic: true, Fri, "Abby");
        Assert.Equal("Client ko aaj shaam tak update bhej dena", d.Title);
        Assert.Equal("Priya", d.Owner);
        Assert.Equal(Fri, d.Due);                                   // "aaj"
        Assert.Equal("Priya, client ko aaj shaam tak update bhej dena.", d.Evidence);
    }

    [Fact]
    public void I_will_belongs_to_whoever_said_it()
    {
        var mine = LineTodo.Draft("Main lead import service mein email compare fix kar dunga kal tak", "", fromMic: true, Fri, "Abby");
        Assert.Equal("me", mine.Owner);
        Assert.Equal(Fri.AddDays(1), mine.Due);

        var theirs = LineTodo.Draft("I'll push the merge request by Monday", "Ravi", fromMic: false, Fri, "Abby");
        Assert.Equal("Ravi", theirs.Owner);
        Assert.Equal(new DateOnly(2026, 11, 16), theirs.Due);
    }

    [Fact]
    public void A_named_owner_who_is_me_becomes_me_and_priority_is_read()
    {
        var d = LineTodo.Draft("This is a P0, Abby will fix the invoice API timeout by today", "Priya", fromMic: false, Fri, "Abby");
        Assert.Equal("me", d.Owner);
        Assert.Equal("P0", d.Priority);
        Assert.Equal(Fri, d.Due);
    }

    [Fact]
    public void Plain_lines_are_mine_with_no_priority_and_fillers_are_not_names()
    {
        var d = LineTodo.Draft("Okay, check the dashboard filter", "Voice 2", fromMic: false, Fri, "Abby");
        Assert.Equal("me", d.Owner);
        Assert.Equal("Okay, check the dashboard filter", d.Title);
        Assert.Equal(Priorities.None, d.Priority);
        Assert.Null(d.Due);
    }

    [Fact]
    public void Long_lines_are_cut_and_spaces_tidied()
    {
        var d = LineTodo.Draft("  please   " + new string('x', 400) + "  ", "", fromMic: true, Fri, "");
        Assert.Equal(200, d.Title.Length);
        Assert.EndsWith("…", d.Title, StringComparison.Ordinal);
        Assert.StartsWith("Please x", d.Title, StringComparison.Ordinal);
        Assert.Equal(300, d.Evidence.Length);
    }
}
