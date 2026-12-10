namespace SvaraSaar.Core;

/// <summary>One conversation for the insights: when, how long, which app.</summary>
public sealed record InsightMeeting(long Id, DateOnly Day, DateTimeOffset StartedAt, DateTimeOffset EndedAt, string? App, string? Title);

/// <summary>Seconds of speech by one voice in one conversation ("me" = your microphone or your own voice).</summary>
public sealed record InsightTalk(long ConversationId, string Speaker, bool IsMe, double Seconds);

public sealed record DayLoad(DateOnly Day, int Meetings, double Minutes);

public sealed record SpeakerShare(string Name, bool IsMe, double Minutes, double Share);

public sealed record AppShare(string App, int Meetings, double Minutes);

/// <summary>Where the time went over a range of days.</summary>
public sealed record Insights(
    DateOnly From,
    DateOnly To,
    int Meetings,
    double MeetingMinutes,
    double AverageMinutes,
    double MySpeakingShare,
    IReadOnlyList<DayLoad> Days,
    IReadOnlyList<SpeakerShare> Speakers,
    IReadOnlyList<AppShare> Apps,
    IReadOnlyList<InsightMeeting> Longest,
    int TodosFromMeetings,
    int TodosForMe)
{
    public DayLoad? BusiestDay => Days.Where(d => d.Minutes > 0).OrderByDescending(d => d.Minutes).FirstOrDefault();
}

/// <summary>
/// Meeting hours per day, who talked how much, which call apps and the longest meetings, from what is already stored:
/// conversation times and the length of each transcript line. Speaking time counts the transcribed lines, so silence
/// and talk that was not transcribed (private mode, pauses) is not in it. Pure, so it can be tested.
/// </summary>
public static class MeetingInsights
{
    public static Insights Build(DateOnly from, DateOnly to, IReadOnlyList<InsightMeeting> meetings, IReadOnlyList<InsightTalk> talk,
        int todosFromMeetings, int todosForMe)
    {
        ArgumentNullException.ThrowIfNull(meetings);
        ArgumentNullException.ThrowIfNull(talk);
        var inRange = meetings.Where(m => m.Day >= from && m.Day <= to).ToList();
        static double Minutes(InsightMeeting m) => Math.Max(0, (m.EndedAt - m.StartedAt).TotalMinutes);

        var days = new List<DayLoad>();
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            var on = inRange.Where(m => m.Day == d).ToList();
            days.Add(new DayLoad(d, on.Count, Math.Round(on.Sum(Minutes), 1)));
        }

        var ids = inRange.Select(m => m.Id).ToHashSet();
        var spoken = talk.Where(t => ids.Contains(t.ConversationId)).ToList();
        var totalSeconds = spoken.Sum(t => t.Seconds);
        var speakers = spoken
            .GroupBy(t => t.IsMe ? "You" : string.IsNullOrWhiteSpace(t.Speaker) ? "Others (no voice name)" : t.Speaker)
            .Select(g => new SpeakerShare(g.Key, g.First().IsMe, Math.Round(g.Sum(t => t.Seconds) / 60, 1),
                totalSeconds > 0 ? Math.Round(g.Sum(t => t.Seconds) / totalSeconds, 3) : 0))
            .OrderByDescending(s => s.Minutes)
            .ToList();

        var apps = inRange
            .GroupBy(m => string.IsNullOrWhiteSpace(m.App) ? "No call app (in person or imported)" : AppName(m.App))
            .Select(g => new AppShare(g.Key, g.Count(), Math.Round(g.Sum(Minutes), 1)))
            .OrderByDescending(a => a.Minutes)
            .ToList();

        var total = inRange.Sum(Minutes);
        return new Insights(from, to, inRange.Count, Math.Round(total, 1), inRange.Count == 0 ? 0 : Math.Round(total / inRange.Count, 1),
            totalSeconds > 0 ? Math.Round(spoken.Where(t => t.IsMe).Sum(t => t.Seconds) / totalSeconds, 3) : 0,
            days, speakers, apps, [.. inRange.OrderByDescending(Minutes).Take(3)], todosFromMeetings, todosForMe);
    }

    /// <summary>"ms-teams" → "Teams", "zen" → "Zen Browser" …</summary>
    public static string AppName(string app) => app.ToLowerInvariant() switch
    {
        "ms-teams" or "teams" => "Teams",
        "zoom" => "Zoom",
        "webex" or "ciscocollabhost" => "Webex",
        "msedge" => "Edge",
        "chrome" => "Chrome",
        "firefox" => "Firefox",
        "zen" => "Zen Browser",
        "slack" => "Slack",
        "discord" => "Discord",
        "brave" => "Brave",
        _ => char.ToUpperInvariant(app[0]) + app[1..],
    };

    /// <summary>"3 h 25 min", "45 min".</summary>
    public static string Duration(double minutes)
    {
        var m = (int)Math.Round(minutes);
        return m >= 60 ? $"{m / 60} h {m % 60} min" : $"{m} min";
    }
}
