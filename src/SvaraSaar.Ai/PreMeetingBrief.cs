using System.Globalization;
using System.Text;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Text;
using SvaraSaar.Data;

namespace SvaraSaar.Ai;

/// <summary>
/// What to know before a meeting, from SvaraSaar's own notes (no model needed): open to-dos for or about the
/// people attending, questions waiting on them, and what was last discussed with them or about the meeting's subject.
/// </summary>
public sealed class PreMeetingBrief(ConversationStore conversations, NotesStore notes)
{
    public string? Build(Meeting meeting, DateOnly today, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        zone ??= TimeZoneInfo.Local;
        var people = meeting.Attendees.Concat(meeting.Organizer is null ? [] : [meeting.Organizer])
            .Select(FirstName).Where(n => n.Length > 1).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        bool AboutThem(string text) => people.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
        bool AboutSubject(string title) => TextMatching.Similar(title, meeting.Title) >= 0.5;

        var todos = notes.ListTodos(TodoStatus.Open).Where(t => AboutThem(t.Owner) || AboutThem(t.Title) || AboutSubject(t.Title)).Take(8).ToList();
        var questions = Enumerable.Range(0, 14).SelectMany(d => notes.ListNotes(today.AddDays(-d), NoteType.Question))
            .Where(n => AboutThem(n.BodyJson) || AboutSubject(n.Title)).Take(5).ToList();
        var past = Enumerable.Range(1, 30).Select(d => today.AddDays(-d))
            .SelectMany(d => conversations.ListConversations(d))
            .Where(c => c.Title is not null && (AboutSubject(c.Title) || AboutThem(c.Summary ?? "")))
            .OrderByDescending(c => c.StartedAt).Take(3).ToList();
        if (todos.Count == 0 && questions.Count == 0 && past.Count == 0)
        {
            return null;
        }

        var sb = new StringBuilder();
        var when = TimeZoneInfo.ConvertTime(meeting.Start, zone).ToString("HH:mm", CultureInfo.InvariantCulture);
        sb.Append(meeting.Title).Append(" at ").Append(when).AppendLine(people.Count > 0 ? " with " + string.Join(", ", people) : "");
        if (todos.Count > 0)
        {
            sb.AppendLine("Open to-dos:");
            foreach (var t in todos)
            {
                sb.Append("• T").Append(t.Id).Append(' ').Append(t.Title).AppendLine(t.IsMine ? "" : $" (waiting on {t.Owner})");
            }
        }

        if (questions.Count > 0)
        {
            sb.AppendLine("Open questions:");
            foreach (var q in questions)
            {
                sb.Append("• ").AppendLine(q.Title);
            }
        }

        if (past.Count > 0)
        {
            sb.AppendLine("Last time:");
            foreach (var c in past)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"• {c.LocalDay:dd MMM}: {c.Title}. {c.Summary}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static string FirstName(string nameOrEmail)
    {
        var name = nameOrEmail.Contains('@', StringComparison.Ordinal) ? nameOrEmail[..nameOrEmail.IndexOf('@', StringComparison.Ordinal)] : nameOrEmail;
        return name.Split([' ', '.', '_'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
    }
}
