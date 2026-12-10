using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.Tests;

public class CoreTests
{
    private static readonly ScheduleSettings Schedule = new()
    {
        Lunch = new TimeWindow(new TimeOnly(13, 30), new TimeOnly(14, 15), Enabled: true),
    };

    [Theory]
    [InlineData("2026-11-09T10:00:00", null)]                    // Monday morning
    [InlineData("2026-11-09T08:59:00", "outside work hours")]
    [InlineData("2026-11-09T20:00:00", "outside work hours")]
    [InlineData("2026-11-08T11:00:00", "outside work hours")]    // Sunday
    [InlineData("2026-11-09T13:45:00", "lunch break")]
    public void Schedule_reasons(string local, string? expected) =>
        Assert.Equal(expected, ListeningSchedule.OffReason(Schedule, DateTime.Parse(local, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void TimeWindow_can_cross_midnight()
    {
        var night = new TimeWindow(new TimeOnly(22, 0), new TimeOnly(2, 0));
        Assert.True(night.Contains(new TimeOnly(23, 30)));
        Assert.True(night.Contains(new TimeOnly(1, 0)));
        Assert.False(night.Contains(new TimeOnly(12, 0)));
    }

    [Fact]
    public void Grouping_uses_gap_and_part_length()
    {
        var start = new DateTimeOffset(2026, 11, 9, 23, 50, 0, TimeSpan.Zero);
        var end = start.AddMinutes(5);
        Assert.True(ConversationGrouping.Continues(start, end, end.AddMinutes(3), 4, 20));   // across midnight
        Assert.False(ConversationGrouping.Continues(start, end, end.AddMinutes(5), 4, 20));  // gap too long
        Assert.False(ConversationGrouping.Continues(start, start.AddMinutes(19), start.AddMinutes(20), 4, 20)); // part full
    }

    [Fact]
    public void Priorities_sort_most_urgent_first()
    {
        string[] labels = ["P2", "none", "P0-1", "P0", "bogus"];
        Assert.Equal(["P0", "P0-1", "P2", "none", "bogus"], labels.OrderBy(Priorities.Rank));
        Assert.True(Priorities.IsValid("P0-3"));
        Assert.False(Priorities.IsValid("P4"));
    }
}
