using System.Globalization;
using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Data;

namespace SvaraSaar.Ai;

/// <summary>"Agenda for the next meeting" from the stores (the Meetings page and the MCP tool share it).</summary>
public static class Agenda
{
    /// <summary>Null when there is no such conversation.</summary>
    public static string? Build(ConversationStore conversations, NotesStore notes, long conversationId, string myName, TimeZoneInfo zone, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(conversations);
        ArgumentNullException.ThrowIfNull(notes);
        if (conversations.GetConversation(conversationId) is not { } c)
        {
            return null;
        }

        var me = string.IsNullOrWhiteSpace(myName) ? "me" : myName.Trim();
        var moments = conversations.Highlights(conversationId).Select(l =>
            $"{TimeZoneInfo.ConvertTime(l.At, zone).ToString("HH:mm", CultureInfo.InvariantCulture)} " +
            $"{(l.Speaker.Length > 0 ? l.Speaker : l.Source == AudioSourceKind.Me ? me : "Call")}: {l.Text}").ToList();
        return NextAgenda.Build(c, notes.PeopleIn(conversationId),
            [.. notes.ListNotes(c.LocalDay).Where(n => n.ConversationId == conversationId)],
            [.. notes.ListTodos(null).Where(t => t.ConversationId == conversationId)],
            moments, myName, today);
    }
}
