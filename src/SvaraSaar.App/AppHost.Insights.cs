using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Data;

namespace SvaraSaar.App;

/// <summary>Meeting insights: where the time went over a range of days.</summary>
public sealed partial class AppHost
{
    public Insights MeetingInsightsFor(DateOnly from, DateOnly to)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var conversations = new ConversationStore(db, Settings.Conversations);
        var meetings = conversations.ListConversations(from, to)
            .Select(c => new InsightMeeting(c.Id, c.LocalDay, c.StartedAt, c.EndedAt, c.SourceApp, c.Title))
            .ToList();
        var ids = meetings.Select(m => m.Id).ToHashSet();
        var talk = conversations.TalkTime(from, to).Select(t => new InsightTalk(t.ConversationId, t.Speaker, t.IsMe, t.Seconds)).ToList();
        var todos = new NotesStore(db).ListTodos(null, 5000).Where(t => t.ConversationId is { } c && ids.Contains(c) && t.Status != TodoStatus.Dropped).ToList();
        return MeetingInsights.Build(from, to, meetings, talk, todos.Count, todos.Count(t => t.IsMine));
    }
}
