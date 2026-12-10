using Microsoft.Data.Sqlite;
using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Tests;

public sealed class InsightsTests : IDisposable
{
    private static readonly TimeZoneInfo India = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");
    private static readonly DateTimeOffset Mon = new(2026, 11, 9, 10, 0, 0, TimeSpan.FromHours(5.5));
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-insights-" + Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _db;

    public InsightsTests()
    {
        Directory.CreateDirectory(_dir);
        _db = SvaraSaarDatabase.Open(Path.Combine(_dir, "i.db"), "k");
    }

    public void Dispose()
    {
        _db.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Talk_time_is_counted_per_voice_and_mine_is_marked()
    {
        var store = new ConversationStore(_db, new ConversationSettings(), India);
        var a = store.AddSegment(new NewSegment(Mon, Mon.AddSeconds(20), AudioSourceKind.Call, "invoice API ka timeout dekh lo"));
        store.AddSegment(new NewSegment(Mon.AddSeconds(25), Mon.AddSeconds(35), AudioSourceKind.Me, "haan main dekh leta hoon"));
        store.AddSegment(new NewSegment(Mon.AddSeconds(40), Mon.AddSeconds(70), AudioSourceKind.Call, "aur dashboard bhi"));

        var talk = store.TalkTime(new DateOnly(2026, 11, 9), new DateOnly(2026, 11, 9));
        Assert.Equal(50, talk.Where(t => !t.IsMe).Sum(t => t.Seconds), 1);
        Assert.Equal(10, Assert.Single(talk, t => t.IsMe).Seconds, 1);
        Assert.All(talk, t => Assert.Equal(a.ConversationId, t.ConversationId));
        Assert.Empty(store.TalkTime(new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 12)));
    }

    [Fact]
    public void A_week_shows_hours_per_day_shares_apps_and_the_longest_meetings()
    {
        var from = new DateOnly(2026, 11, 9);
        var to = from.AddDays(6);
        InsightMeeting M(long id, int day, int startHour, int minutes, string? app, string title)
        {
            var start = Mon.AddDays(day).AddHours(startHour - 10);
            return new InsightMeeting(id, from.AddDays(day), start, start.AddMinutes(minutes), app, title);
        }

        var meetings = new[]
        {
            M(1, 0, 10, 30, "ms-teams", "Standup"),
            M(2, 0, 15, 60, "zoom", "Client UAT"),
            M(3, 2, 11, 45, "zen", "Sprint review"),
            M(4, 3, 12, 20, null, "Hallway"),
            M(5, 8, 10, 99, "ms-teams", "Next week, not counted"),
        };
        var talk = new[]
        {
            new InsightTalk(1, "", true, 300), new InsightTalk(1, "Ravi", false, 600),
            new InsightTalk(2, "", true, 600), new InsightTalk(2, "Meera", false, 1500),
            new InsightTalk(5, "Ravi", false, 9999),                                   // outside the week
        };

        var i = MeetingInsights.Build(from, to, meetings, talk, todosFromMeetings: 6, todosForMe: 4);

        Assert.Equal((4, 155.0, 38.8), (i.Meetings, i.MeetingMinutes, i.AverageMinutes));
        Assert.Equal(7, i.Days.Count);
        Assert.Equal(new DayLoad(from, 2, 90), i.Days[0]);
        Assert.Equal(from, i.BusiestDay!.Day);
        Assert.Equal(0.3, i.MySpeakingShare, 3);                                     // 900 of 3,000 seconds
        Assert.Equal(["Meera", "You", "Ravi"], i.Speakers.Select(s => s.Name));
        Assert.True(i.Speakers.Single(s => s.Name == "You").IsMe);
        Assert.Equal(["Zoom", "Zen Browser", "Teams", "No call app (in person or imported)"], i.Apps.Select(a => a.App));
        Assert.Equal(["Client UAT", "Sprint review", "Standup"], i.Longest.Select(m => m.Title));
        Assert.Equal((6, 4), (i.TodosFromMeetings, i.TodosForMe));
        Assert.Equal("2 h 35 min", MeetingInsights.Duration(i.MeetingMinutes));
        Assert.Equal("45 min", MeetingInsights.Duration(45));
    }

    [Fact]
    public void An_empty_week_has_zeroes_not_errors()
    {
        var from = new DateOnly(2026, 11, 9);
        var i = MeetingInsights.Build(from, from.AddDays(6), [], [], 0, 0);
        Assert.Equal((0, 0.0, 0.0, 0.0), (i.Meetings, i.MeetingMinutes, i.AverageMinutes, i.MySpeakingShare));
        Assert.Null(i.BusiestDay);
        Assert.Empty(i.Speakers);
        Assert.Equal(7, i.Days.Count);
    }
}
