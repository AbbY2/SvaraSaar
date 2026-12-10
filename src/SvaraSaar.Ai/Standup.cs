using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Ai;

/// <summary>The stand-up draft from the stores (the app's Today button and the MCP tool share it).</summary>
public static class Standup
{
    public static string Build(ConversationStore conversations, NotesStore notes, ScheduleSettings schedule, DateOnly today, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(conversations);
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(schedule);
        var yesterday = StandupDraft.PreviousWorkDay(today, schedule.WorkDays);
        return StandupDraft.Build(today, yesterday, notes.TodosDoneOn(yesterday, zone), conversations.ListConversations(yesterday),
            notes.ListTodos(TodoStatus.Open));
    }
}
