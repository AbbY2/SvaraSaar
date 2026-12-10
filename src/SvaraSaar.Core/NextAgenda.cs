using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using SvaraSaar.Core.Model;

namespace SvaraSaar.Core;

/// <summary>
/// "Agenda for the next meeting" from one meeting: its open action items (with owners and due dates), the questions it
/// left open, the decisions to confirm, and the key moments you starred, as plain text to paste into the invite.
/// No model; nothing is sent.
/// </summary>
public static class NextAgenda
{
    public static string Build(Conversation meeting, IReadOnlyList<string> people, IReadOnlyList<Note> notes, IReadOnlyList<Todo> todos,
        IReadOnlyList<string> keyMoments, string myName, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(todos);
        ArgumentNullException.ThrowIfNull(keyMoments);
        var me = string.IsNullOrWhiteSpace(myName) || myName.Equals("me", StringComparison.OrdinalIgnoreCase) ? "me" : myName.Trim();
        string Who(string owner) => owner.Equals("me", StringComparison.OrdinalIgnoreCase) ? me : owner.Trim();
        var title = string.IsNullOrWhiteSpace(meeting.Title) ? "our last meeting" : meeting.Title.Trim();
        var text = new StringBuilder();
        text.Append("Agenda: follow-up to ").Append(title).Append(" (").Append(Day(meeting.LocalDay)).AppendLine(")");
        var with = people.Where(p => !string.IsNullOrWhiteSpace(p) && !p.Equals(me, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (with.Count > 0)
        {
            text.Append("With: ").AppendLine(string.Join(", ", with));
        }

        text.AppendLine();
        var n = 0;
        var actions = todos.Where(t => t.Status == TodoStatus.Open)
            .OrderBy(t => t.Due is { } d && d < today ? 0 : 1).ThenBy(t => Priorities.Rank(t.Priority)).ThenBy(t => t.Id)
            .Select(t => $"{t.Title} ({Who(t.Owner)}" + (t.Due is { } due ? (due < today ? $", was due {Day(due)}" : $", due {Day(due)}") : "") + ")")
            .ToList();
        Section(text, ref n, "Status of action items", actions);
        Section(text, ref n, "Open questions", [.. notes.Where(x => x.Type == NoteType.Question).Select(Question)]);
        Section(text, ref n, "Decisions to confirm", [.. notes.Where(x => x.Type == NoteType.Decision).Select(x => x.Title)]);
        Section(text, ref n, "Key moments to come back to", [.. keyMoments]);
        text.Append(++n).AppendLine(". Anything else");
        return text.ToString().TrimEnd();
    }

    private static string Day(DateOnly d) => d.ToString("ddd d MMM", CultureInfo.InvariantCulture);

    // A question note's "question" field when there is one (its title otherwise), and who it is waiting on.
    private static string Question(Note note)
    {
        var body = JsonNode.Parse(string.IsNullOrWhiteSpace(note.BodyJson) ? "{}" : note.BodyJson) as JsonObject;
        var question = body?["question"]?.ToString() is { Length: > 0 } q ? q : note.Title;
        return body?["waiting_on"]?.ToString() is { Length: > 0 } w ? $"{question} (waiting on {w})" : question;
    }

    private static void Section(StringBuilder text, ref int n, string heading, List<string> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        text.Append(++n).Append(". ").AppendLine(heading);
        foreach (var item in items.Take(10))
        {
            text.Append("   • ").AppendLine(item);
        }

        if (items.Count > 10)
        {
            text.Append("   • and ").Append(items.Count - 10).AppendLine(" more");
        }

        text.AppendLine();
    }
}
