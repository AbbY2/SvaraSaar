using System.Globalization;
using System.Text;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Core;

/// <summary>
/// "My stand-up": yesterday, today and blockers from the to-dos and calls SvaraSaar already has, as plain text to
/// paste into a Teams or Slack thread. Yesterday is the last work day before today (Monday looks back to Friday or
/// Saturday, by the work days in Settings). No model is called and nothing leaves the PC.
/// </summary>
public static class StandupDraft
{
    public const int MaxPerSection = 6;

    /// <summary>The last work day before <paramref name="today"/>; yesterday when no work days are set.</summary>
    public static DateOnly PreviousWorkDay(DateOnly today, IReadOnlyCollection<DayOfWeek> workDays)
    {
        ArgumentNullException.ThrowIfNull(workDays);
        for (var d = today.AddDays(-1); d >= today.AddDays(-7); d = d.AddDays(-1))
        {
            if (workDays.Count == 0 || workDays.Contains(d.DayOfWeek))
            {
                return d;
            }
        }

        return today.AddDays(-1);
    }

    /// <summary>The draft. <paramref name="done"/>: to-dos finished on <paramref name="yesterday"/>; <paramref name="calls"/>: that day's calls.</summary>
    public static string Build(DateOnly today, DateOnly yesterday, IReadOnlyList<Todo> done, IReadOnlyList<Conversation> calls,
        IReadOnlyList<Todo> open)
    {
        ArgumentNullException.ThrowIfNull(done);
        ArgumentNullException.ThrowIfNull(calls);
        ArgumentNullException.ThrowIfNull(open);
        var text = new StringBuilder();
        var yesterdayName = yesterday == today.AddDays(-1) ? "Yesterday" : yesterday.ToString("dddd", CultureInfo.InvariantCulture);

        text.Append(yesterdayName).Append(" (").Append(yesterday.ToString("ddd d MMM", CultureInfo.InvariantCulture)).AppendLine(")");
        var finished = done.Where(t => t.IsMine).Select(t => t.Title).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Bullets(text, finished, "Nothing marked done");
        var titled = calls.Where(c => c.Category != ConversationCategory.SmallTalk && !string.IsNullOrWhiteSpace(c.Title))
            .Select(c => c.Title!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (titled.Count > 0)
        {
            text.Append("• Calls: ").AppendLine(string.Join(", ", titled.Take(MaxPerSection)) + (titled.Count > MaxPerSection ? $" and {titled.Count - MaxPerSection} more" : ""));
        }

        text.AppendLine().AppendLine("Today");
        var mine = open.Where(t => t.IsMine && t.Status == TodoStatus.Open)
            .OrderBy(t => t.Due is { } d && d <= today ? 0 : 1)
            .ThenBy(t => Priorities.Rank(t.Priority))
            .ThenBy(t => t.Due ?? DateOnly.MaxValue)
            .ThenBy(t => t.Id)
            .Select(t => t.Title + Tags(t, today)).ToList();
        Bullets(text, mine, "No open to-dos");

        text.AppendLine().AppendLine("Blockers");
        var waiting = open.Where(t => !t.IsMine && t.Status == TodoStatus.Open).OrderBy(t => t.LocalDay).ThenBy(t => t.Id)
            .Select(t => $"Waiting on {t.Owner}: {t.Title} (since {t.LocalDay.ToString("ddd d MMM", CultureInfo.InvariantCulture)})").ToList();
        Bullets(text, waiting, "None");
        return text.ToString().TrimEnd();
    }

    private static void Bullets(StringBuilder text, List<string> items, string none)
    {
        if (items.Count == 0)
        {
            text.Append("• ").AppendLine(none);
            return;
        }

        foreach (var item in items.Take(MaxPerSection))
        {
            text.Append("• ").AppendLine(item);
        }

        if (items.Count > MaxPerSection)
        {
            text.Append("• and ").Append(items.Count - MaxPerSection).AppendLine(" more");
        }
    }

    // " (P0, due today)", " (overdue since Wed 25 Nov)", " (due Fri 4 Dec)".
    private static string Tags(Todo t, DateOnly today)
    {
        var tags = new List<string>();
        if (t.Priority != Priorities.None)
        {
            tags.Add(t.Priority);
        }

        if (t.Due is { } due)
        {
            tags.Add(due == today ? "due today" : due < today ? $"overdue since {due.ToString("ddd d MMM", CultureInfo.InvariantCulture)}"
                : $"due {due.ToString("ddd d MMM", CultureInfo.InvariantCulture)}");
        }

        return tags.Count == 0 ? "" : $" ({string.Join(", ", tags)})";
    }
}
