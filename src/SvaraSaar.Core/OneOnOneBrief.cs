using System.Globalization;
using System.Text;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Core;

/// <summary>
/// "1:1 prep" for one person: what they owe you, what you owe from your calls with them, and your recent calls
/// together, as plain text to read before talking or paste into a chat. Built from what SvaraSaar already has; no model.
/// </summary>
public static class OneOnOneBrief
{
    public const int MaxPerSection = 8;
    public const int RecentCalls = 5;

    /// <summary><paramref name="calls"/>: conversations with the person, newest first. <paramref name="open"/>: all open to-dos.</summary>
    public static string Build(string name, IReadOnlyList<Conversation> calls, IReadOnlyList<Todo> open, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(calls);
        ArgumentNullException.ThrowIfNull(open);
        var who = name.Trim();
        var text = new StringBuilder();
        text.Append(who).Append(": 1:1 prep");
        if (calls.Count > 0)
        {
            var last = calls[0].LocalDay;
            text.Append(" (last talked ").Append(last == today ? "today" : last == today.AddDays(-1) ? "yesterday" : Day(last)).Append(')');
        }

        text.AppendLine().AppendLine();

        var theirs = open.Where(t => t.Status == TodoStatus.Open && t.Owner.Trim().Equals(who, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => Priorities.Rank(t.Priority)).ThenBy(t => t.LocalDay).ThenBy(t => t.Id)
            .Select(t => t.Title + Tags(t, today, since: true)).ToList();
        Section(text, $"{who} owes you", theirs, "Nothing open");

        var withThem = calls.Select(c => c.Id).ToHashSet();
        var mine = open.Where(t => t.Status == TodoStatus.Open && t.IsMine && t.ConversationId is { } c && withThem.Contains(c))
            .OrderBy(t => t.Due is { } d && d <= today ? 0 : 1).ThenBy(t => Priorities.Rank(t.Priority)).ThenBy(t => t.Id)
            .Select(t => t.Title + Tags(t, today, since: false)).ToList();
        Section(text, $"You owe from your calls with {who}", mine, "Nothing open");

        var recent = calls.Take(RecentCalls).Select(c =>
        {
            var line = $"{Day(c.LocalDay)}: {(string.IsNullOrWhiteSpace(c.Title) ? "(no notes yet)" : c.Title.Trim())}";
            var summary = (c.Summary ?? "").Trim();
            return summary.Length == 0 ? line : $"{line}. {(summary.Length > 120 ? summary[..119].TrimEnd() + "…" : summary)}";
        }).ToList();
        Section(text, "Recent calls together", recent, $"No calls with {who} yet");
        return text.ToString().TrimEnd();
    }

    private static string Day(DateOnly d) => d.ToString("ddd d MMM", CultureInfo.InvariantCulture);

    private static void Section(StringBuilder text, string title, List<string> items, string none)
    {
        text.Append(title).Append(" (").Append(items.Count).AppendLine(")");
        if (items.Count == 0)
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

    private static string Tags(Todo t, DateOnly today, bool since)
    {
        var tags = new List<string>();
        if (t.Priority != Priorities.None)
        {
            tags.Add(t.Priority);
        }

        if (t.Due is { } due)
        {
            tags.Add(due == today ? "due today" : due < today ? $"overdue since {Day(due)}" : $"due {Day(due)}");
        }
        else if (since)
        {
            tags.Add($"since {Day(t.LocalDay)}");
        }

        return tags.Count == 0 ? "" : $" ({string.Join(", ", tags)})";
    }
}
