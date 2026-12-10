using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Data;

namespace SvaraSaar.Ai;

/// <summary>"My week" from the stores (the app's Today button and the MCP tool share it).</summary>
public static class Week
{
    public static string Build(ConversationStore conversations, NotesStore notes, DateOnly today, TimeZoneInfo zone, string myName)
    {
        ArgumentNullException.ThrowIfNull(conversations);
        ArgumentNullException.ThrowIfNull(notes);
        var monday = WeeklyReview.Monday(today);
        var days = Enumerable.Range(0, today.DayNumber - monday.DayNumber + 1).Select(monday.AddDays).ToList();
        var me = string.IsNullOrWhiteSpace(myName) ? "me" : myName.Trim();
        var moments = days.SelectMany(d => conversations.Highlights(day: d))
            .Select(l => new WeekMoment(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(l.At, zone).Date),
                l.Speaker.Length > 0 ? l.Speaker : l.Source == AudioSourceKind.Me ? me : "Call", l.Text))
            .ToList();
        return WeeklyReview.Build(today,
            conversations.ListConversations(monday, today),
            [.. days.SelectMany(d => notes.TodosDoneOn(d, zone))],
            [.. days.SelectMany(d => notes.ListNotes(d, NoteType.Decision))],
            moments,
            notes.ListTodos(TodoStatus.Open));
    }
}
