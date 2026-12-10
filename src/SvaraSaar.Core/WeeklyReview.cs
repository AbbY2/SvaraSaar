using System.Globalization;
using System.Text;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Core;

/// <summary>What one starred line says, for the weekly review (day, who, words).</summary>
public sealed record WeekMoment(DateOnly Day, string Who, string Text);

/// <summary>
/// "My week": Monday to today on one page, from what SvaraSaar already has: calls (count, time, titles), what you
/// finished, decisions, starred key moments, what is still yours, and what you are waiting on others for. Plain text to
/// paste into a weekly update; no model, nothing leaves the PC.
/// </summary>
public static class WeeklyReview
{
    public const int MaxPerSection = 8;

    /// <summary>The Monday of the week <paramref name="day"/> is in.</summary>
    public static DateOnly Monday(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    public static string Build(DateOnly today, IReadOnlyList<Conversation> calls, IReadOnlyList<Todo> done, IReadOnlyList<Note> decisions,
        IReadOnlyList<WeekMoment> moments, IReadOnlyList<Todo> open)
    {
        ArgumentNullException.ThrowIfNull(calls);
        ArgumentNullException.ThrowIfNull(done);
        ArgumentNullException.ThrowIfNull(decisions);
        ArgumentNullException.ThrowIfNull(moments);
        ArgumentNullException.ThrowIfNull(open);
        var monday = Monday(today);
        var text = new StringBuilder();
        text.Append("My week: ").Append(Day(monday)).Append(" – ").AppendLine(Day(today)).AppendLine();

        var work = calls.Where(c => c.Category != ConversationCategory.SmallTalk).ToList();
        var minutes = work.Sum(c => Math.Max(1, (c.EndedAt - c.StartedAt).TotalMinutes));
        text.Append("Calls (").Append(work.Count).Append(work.Count == 0 ? "" : ", " + MeetingInsights.Duration(minutes)).AppendLine(")");
        Bullets(text, [.. work.OrderBy(c => c.StartedAt).Select(c => $"{c.LocalDay.ToString("ddd", CultureInfo.InvariantCulture)}: {(string.IsNullOrWhiteSpace(c.Title) ? "(no notes yet)" : c.Title.Trim())}")],
            "No calls noted");

        text.Append("Done (").Append(done.Count(t => t.IsMine)).AppendLine(")");
        Bullets(text, [.. done.Where(t => t.IsMine).Select(t => t.Title)], "Nothing marked done");

        text.Append("Decisions (").Append(decisions.Count).AppendLine(")");
        Bullets(text, [.. decisions.Select(n => n.Title)], "None noted");

        if (moments.Count > 0)
        {
            text.Append("Key moments (").Append(moments.Count).AppendLine(")");
            Bullets(text, [.. moments.Select(m => $"{m.Day.ToString("ddd", CultureInfo.InvariantCulture)}, {m.Who}: {m.Text}")], "");
        }

        var mine = open.Where(t => t.IsMine && t.Status == TodoStatus.Open)
            .OrderBy(t => t.Due is { } d && d <= today ? 0 : 1).ThenBy(t => Priorities.Rank(t.Priority)).ThenBy(t => t.Due ?? DateOnly.MaxValue).ThenBy(t => t.Id)
            .Select(t => (t.Title, Tags: new[] { t.Priority == Priorities.None ? "" : t.Priority, t.Due is { } due && due < today ? "overdue" : "" }.Where(s => s.Length > 0).ToList()))
            .Select(x => x.Tags.Count == 0 ? x.Title : $"{x.Title} ({string.Join(", ", x.Tags)})")
            .ToList();
        text.Append("Still open for me (").Append(mine.Count).AppendLine(")");
        Bullets(text, mine, "Nothing open");

        var waiting = open.Where(t => !t.IsMine && t.Status == TodoStatus.Open).OrderBy(t => t.LocalDay).ThenBy(t => t.Id)
            .Select(t => $"{t.Owner}: {t.Title} (since {Day(t.LocalDay)})").ToList();
        text.Append("Waiting on others (").Append(waiting.Count).AppendLine(")");
        Bullets(text, waiting, "Nothing");
        return text.ToString().TrimEnd();
    }

    private static string Day(DateOnly d) => d.ToString("ddd d MMM", CultureInfo.InvariantCulture);

    private static void Bullets(StringBuilder text, List<string> items, string none)
    {
        if (items.Count == 0 && none.Length > 0)
        {
            text.Append("• ").AppendLine(none);
        }

        foreach (var item in items.Take(MaxPerSection))
        {
            text.Append("• ").AppendLine(item);
        }

        if (items.Count > MaxPerSection)
        {
            text.Append("• and ").Append(items.Count - MaxPerSection).AppendLine(" more");
        }

        text.AppendLine();
    }
}
