using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Nodes;
using ModelContextProtocol.Server;
using SvaraSaar.Ai;
using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Mcp;

/// <summary>
/// Tools for Claude Code, Claude Desktop, VS Code and other MCP clients: read the day, work through
/// to-dos, and make notes for conversations without any API key (the assistant is the model).
/// </summary>
[McpServerToolType]
internal sealed class NotesTools(ConversationStore conversations, NotesStore notes, SpeakerStore speakers, ExtractionImporter importer, DailyHandoff handoff, SvaraSaarSettings settings, EventLog events, CalendarStore calendar, MeetingRecall recall, ComplianceLedger compliance, TeamStore team, MeaningSearch? meaning = null)
{
    [McpServerTool(Name = "get_team_topics", ReadOnly = true)]
    [Description("Topics teammates shared with the user's team (as of the app's last sync): title, author, summary, dated points, notes and to-dos. " +
                 "Read-only; there are no transcripts. Use it for 'what is the team working on' or before a team meeting.")]
    public object GetTeamTopics()
    {
        var state = team.State();
        return new
        {
            team = state?.Name,
            synced = state?.LastSync,
            topics = team.Items().Select(i => new { i.Title, author = i.AuthorName, i.Project, i.Summary, updated = i.UpdatedAt, content = System.Text.Json.Nodes.JsonNode.Parse(i.ContentJson) }),
        };
    }

    [McpServerTool(Name = "get_compliance", ReadOnly = true)]
    [Description("Compliance mode status: on or off, how many audit records, the seal (head hash), and whether the sealed record checks out. " +
                 "When it is on, every change you make with these tools is recorded in the audit trail, and transcript text cannot be changed.")]
    public object GetCompliance()
    {
        var status = compliance.Status();
        var check = compliance.Verify();
        return new
        {
            enabled = status.Enabled,
            since = status.ChangedAt,
            records = status.Records,
            unsealed = status.Unsealed,
            seal = status.HeadHash,
            chain_intact = check.ChainIntact,
            broken_at = check.BrokenAt,
            changed_outside = check.ChangedOutside,
        };
    }

    [McpServerTool(Name = "get_meeting_minutes", ReadOnly = true)]
    [Description("Minutes of meeting (MoM) for one conversation as Markdown, ready to paste into an email or chat: date, time, " +
                 "platform, attendees, summary, discussion points, decisions, notes and an action-item table (owner, due, priority, " +
                 "status). The user's own to-dos are written with their name. include_transcript adds every line heard.")]
    public string GetMeetingMinutes(long conversation_id, bool include_transcript = false)
    {
        var c = conversations.GetConversation(conversation_id) ?? throw new ArgumentException($"conversation {conversation_id} not found");
        var minutes = MeetingMinutes.Build(c, conversations.Points(conversation_id),
            notes.ListNotes(c.LocalDay).Where(n => n.ConversationId == conversation_id),
            notes.ListTodos(null).Where(t => t.ConversationId == conversation_id),
            notes.PeopleIn(conversation_id), include_transcript ? conversations.Lines(conversation_id) : null, settings.Notes.MyName,
            highlights: conversations.Highlights(conversation_id));
        return MeetingMinutes.Markdown(minutes);
    }

    [McpServerTool(Name = "get_meeting_insights", ReadOnly = true)]
    [Description("Where the user's meeting time went between two days (yyyy-MM-dd, inclusive; empty = this week, Monday to Sunday): " +
                 "meetings, total and average minutes, minutes per day, each speaker's speaking minutes and share (\"You\" is the user), " +
                 "call apps, the longest meetings and how many to-dos the meetings made. Speaking time counts transcribed lines only.")]
    public Insights GetMeetingInsights(string from = "", string to = "")
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var a = from.Length == 0 ? monday : DateOnly.ParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var b = to.Length == 0 ? (from.Length == 0 ? monday.AddDays(6) : a) : DateOnly.ParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (b < a || b.DayNumber - a.DayNumber > 366)
        {
            throw new ArgumentException("'to' must be on or after 'from', at most a year later.");
        }

        var meetings = conversations.ListConversations(a, b)
            .Select(c => new InsightMeeting(c.Id, c.LocalDay, c.StartedAt, c.EndedAt, c.SourceApp, c.Title)).ToList();
        var ids = meetings.Select(m => m.Id).ToHashSet();
        var talk = conversations.TalkTime(a, b).Select(t => new InsightTalk(t.ConversationId, t.Speaker, t.IsMe, t.Seconds)).ToList();
        var todos = notes.ListTodos(null, 5000).Where(t => t.ConversationId is { } c && ids.Contains(c) && t.Status != TodoStatus.Dropped).ToList();
        return MeetingInsights.Build(a, b, meetings, talk, todos.Count, todos.Count(t => t.IsMine));
    }

    [McpServerTool(Name = "get_commitments", ReadOnly = true)]
    [Description("The commitments digest as Markdown: promises the user made and promises made to them (overdue and stale first, with who, " +
                 "where and the words heard), plus what was kept and made in the week. week: 'last' (Monday to Sunday), or empty for this week so far.")]
    public string GetCommitments(string week = "")
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var start = CommitmentTracker.WeekStart(today).AddDays(week.Equals("last", StringComparison.OrdinalIgnoreCase) ? -7 : 0);
        return new CommitmentTracker(conversations, notes, settings.Commitments, settings.Notes.MyName).Digest(today, start);
    }

    [McpServerTool(Name = "ask_all_meetings", ReadOnly = true)]
    [Description("Find what was said, decided or promised about a question across ALL meetings (any date). Reads time phrases " +
                 "('last month', 'pichle hafte', 'in October') and names from the question. Returns excerpts grouped by meeting " +
                 "(<meeting id day title>); answer from them only, say when and who, and quote the exact words with the meeting id. " +
                 "from/to (YYYY-MM-DD) override the dates.")]
    public object AskAllMeetings(string question, string from = "", string to = "")
    {
        var people = speakers.People(0).Select(p => p.Name).Where(n => !SpeakerStore.IsPlaceholder(n));
        var (scope, passages, excerpts) = new MeetingRecallAssistant(recall, conversations, null, meaning).Gather(question, DateOnly.FromDateTime(DateTime.Now), people,
            from.Length > 0 ? Day(from) : (DateOnly?)null, to.Length > 0 ? Day(to) : (DateOnly?)null);
        return new
        {
            searched_for = scope.Terms,
            people = scope.People,
            dates = scope.When,
            from = scope.From == DateOnly.MinValue ? "" : scope.From.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            to = scope.To.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            matches = passages.Count,
            excerpts = passages.Count > 0 ? excerpts : "Nothing matched. Try other words (Hinglish and English both work) or call search.",
        };
    }

    [McpServerTool(Name = "get_day", ReadOnly = true)]
    [Description("The day's hand-off as Markdown: open to-dos by priority with quotes, waiting on others, done today, every point per topic, notes, conversations.")]
    public string GetDay([Description("YYYY-MM-DD, or empty for today")] string day = "") => handoff.Build(Day(day));

    [McpServerTool(Name = "get_person_brief", ReadOnly = true)]
    [Description("1:1 prep for one person, as plain text: their open to-dos (what they owe the user), the user's open to-dos from calls with them, and their recent calls together with a line of summary. name: as in list_people (case does not matter).")]
    public string GetPersonBrief([Description("The person's name, for example Priya")] string name)
    {
        var person = speakers.People(0).FirstOrDefault(p => p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        var who = person?.Name ?? name.Trim();
        return OneOnOneBrief.Build(who, conversations.ConversationsWith(person?.Id, who), notes.ListTodos(TodoStatus.Open), DateOnly.FromDateTime(DateTime.Now));
    }

    [McpServerTool(Name = "get_next_agenda", ReadOnly = true)]
    [Description("An agenda for the follow-up to one meeting, as plain text: status of its open action items (owners, due dates), its open questions, decisions to confirm, and key moments the user starred. Ready to paste into the invite.")]
    public string GetNextAgenda([Description("Conversation id")] long conversation_id) =>
        Agenda.Build(conversations, notes, conversation_id, settings.Notes.MyName, TimeZoneInfo.Local, DateOnly.FromDateTime(DateTime.Now))
        ?? $"No conversation {conversation_id}.";

    [McpServerTool(Name = "get_week", ReadOnly = true)]
    [Description("The user's week so far (Monday to today) as plain text: calls (count, total time, titles), to-dos finished, decisions, starred key moments, what is still open for them, and what they are waiting on others for. Ready for a weekly update.")]
    public string GetWeek([Description("A day in the week, YYYY-MM-DD, or empty for this week")] string day = "") =>
        Week.Build(conversations, notes, Day(day), TimeZoneInfo.Local, settings.Notes.MyName);

    [McpServerTool(Name = "get_standup", ReadOnly = true)]
    [Description("The user's stand-up as plain text: what they finished on their last work day (and its calls), their open to-dos for today (overdue and due first, then by priority), and blockers (to-dos they are waiting on others for). Ready to paste into Teams or Slack.")]
    public string GetStandup([Description("YYYY-MM-DD, or empty for today")] string day = "") =>
        Standup.Build(conversations, notes, settings.Schedule, Day(day), TimeZoneInfo.Local);

    [McpServerTool(Name = "list_conversations", ReadOnly = true)]
    [Description("Conversations of one day with their time, status and title.")]
    public IReadOnlyList<object> ListConversations([Description("YYYY-MM-DD, or empty for today")] string day = "") =>
        [.. conversations.ListConversations(Day(day)).Select(c => (object)new
        {
            c.Id,
            Started = c.StartedAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture),
            Ended = c.EndedAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture),
            Status = EnumNames.ToText(c.Status),
            c.Title,
            c.Summary,
        })];

    [McpServerTool(Name = "get_transcript", ReadOnly = true)]
    [Description("Full transcript of one conversation: lines like '[HH:MM:SS Name (me|call)] text'.")]
    public string GetTranscript([Description("Conversation id")] long conversationId) => conversations.Transcript(conversationId);

    [McpServerTool(Name = "search", ReadOnly = true)]
    [Description("Full-text search over everything heard, all notes and all to-dos (Hindi and English).")]
    public IReadOnlyList<SearchHit> Search([Description("Words to find; every word must match")] string query) => conversations.Search(query, 30);

    [McpServerTool(Name = "list_todos", ReadOnly = true)]
    [Description("To-dos, most urgent first. status: open | done | dropped | all.")]
    public IReadOnlyList<object> ListTodos(string status = "open") =>
        [.. notes.ListTodos(status == "all" ? null : EnumNames.Parse<TodoStatus>(status) ?? TodoStatus.Open).Select(t => (object)new
        {
            t.Id, t.Title, t.Detail, t.Priority, t.Owner, Due = t.Due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Status = EnumNames.ToText(t.Status), Stage = EnumNames.ToText(t.Stage), Kind = EnumNames.ToText(t.Kind),
            t.Project, t.Evidence, t.Confidence, t.TopicId, t.ConversationId,
        })];

    [McpServerTool(Name = "update_todo")]
    [Description("Change a to-do. status: open | done | dropped; stage: todo | doing | blocked. Add a comment saying what you did (files, commit).")]
    public object UpdateTodo(long id, string status = "", string stage = "", string comment = "", string priority = "", string due = "")
    {
        var change = new TodoChange(
            Status: status.Length == 0 ? null : EnumNames.Parse<TodoStatus>(status) ?? throw new ArgumentException("status must be open, done or dropped"),
            Stage: stage.Length == 0 ? null : EnumNames.Parse<TodoStage>(stage) ?? throw new ArgumentException("stage must be todo, doing or blocked"),
            Priority: priority.Length == 0 ? null : priority,
            Due: due.Length == 0 ? null : DateOnly.ParseExact(due, "yyyy-MM-dd", CultureInfo.InvariantCulture));
        var updated = notes.UpdateTodo(id, change, comment, byUser: true) ?? throw new ArgumentException($"to-do {id} not found");
        return new { updated.Id, updated.Title, Status = EnumNames.ToText(updated.Status), Stage = EnumNames.ToText(updated.Stage), Log = notes.ReadLog(id) };
    }

    [McpServerTool(Name = "add_todo")]
    [Description("Add a to-do, for example a follow-up found while working. remind_at (optional, local time 'yyyy-MM-dd HH:mm') " +
                 "makes the SvaraSaar app show a Windows notification then.")]
    public object AddTodo(string title, string detail = "", string priority = "none", string project = "Other", string due = "", string owner = "me",
        [Description("Local date and time to be reminded, 'yyyy-MM-dd HH:mm'; empty for none.")] string remind_at = "")
    {
        DateTimeOffset? remind = null;
        if (remind_at.Length > 0)
        {
            var local = DateTime.ParseExact(remind_at, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            remind = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        }

        var todo = notes.AddTodo(new Todo(0, DateOnly.FromDateTime(DateTime.Now), title, detail, TodoKind.FollowUp,
            Priorities.IsValid(priority) ? priority : Priorities.None, owner, due.Length == 0 ? null : DateOnly.ParseExact(due, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            project, TodoStatus.Open, Origin: ItemOrigin.Assistant, RemindAt: remind));
        return new { todo.Id, todo.Title, RemindAt = todo.RemindAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) };
    }

    [McpServerTool(Name = "list_topics", ReadOnly = true)]
    [Description("Recent topic cards (one per subject): title, project, current summary, first and last day.")]
    public IReadOnlyList<Topic> ListTopics(int limit = 30) => notes.RecentTopics(limit);

    [McpServerTool(Name = "get_topic", ReadOnly = true)]
    [Description("One topic with its full history: every dated section (summary and every point said), its notes and to-dos.")]
    public TopicDetail GetTopic(long topicId) => notes.GetTopicDetail(topicId) ?? throw new ArgumentException($"topic {topicId} not found");

    [McpServerTool(Name = "get_meeting_for_recap", ReadOnly = true)]
    [Description("One meeting's summary, notes, to-dos and transcript, to draft a follow-up email for the user to review. Never send it yourself.")]
    public string GetMeetingForRecap(long conversationId) =>
        new MeetingAssistant(conversations, notes, NoModel.Instance).RecapInput(conversationId);

    [McpServerTool(Name = "get_topic_merge_guide", ReadOnly = true)]
    [Description("Recent topics and the rules for finding ones that are the same subject (use after save_extraction). Then call merge_topics.")]
    public object GetTopicMergeGuide() => new { instructions = TopicMerger.Prompt, topics = new TopicMerger(notes).Listing() };

    [McpServerTool(Name = "merge_topics")]
    [Description("Merge topics that are the same subject into keep_id. Every dated section, note and to-do moves; nothing is lost.")]
    public TopicMergeResult MergeTopics(long keepId, long[] mergeIds, string reason = "") =>
        new TopicMerger(notes, events).ApplyGroups(System.Text.Json.JsonSerializer.Serialize(
            new { groups = new[] { new { keep_id = keepId, merge_ids = mergeIds, reason } } }));

    [McpServerTool(Name = "list_people", ReadOnly = true)]
    [Description("People recognised by voice, you first. 'Voice N' names are placeholders until the user names them.")]
    public IReadOnlyList<Person> ListPeople() => speakers.People(0);

    [McpServerTool(Name = "get_extraction_guide", ReadOnly = true)]
    [Description("Instructions and JSON schema for turning a conversation into notes and to-dos. Read once before save_extraction. template: general, standup, client, sales, interview or one-on-one (empty = the user's default).")]
    public object GetExtractionGuide(string template = "") =>
        new { instructions = ExtractionPrompt.System(settings.Notes, settings.Speech.Language, template.Length == 0 ? null : template), json_schema = ExtractionSchema.Build(settings.Notes.Projects), templates = NoteTemplates.All.Select(t => new { t.Id, t.Name }) };

    [McpServerTool(Name = "get_unprocessed", ReadOnly = true)]
    [Description("Finished conversations without notes. Each item's 'input' is the exact <context> and <transcript> text to apply the extraction guide to.")]
    public IReadOnlyList<object> GetUnprocessed([Description("YYYY-MM-DD, or empty for all days")] string day = "", int limit = 5)
    {
        conversations.CloseIdle(DateTimeOffset.UtcNow);
        return [.. conversations.AwaitingNotes(day.Length == 0 ? null : Day(day)).Take(limit).Select(c => (object)new
        {
            conversation_id = c.Id,
            day = c.LocalDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            words = conversations.WordCount(c.Id),
            input = ExtractionPrompt.Input(c, conversations.Transcript(c.Id), notes, TimeZoneInfo.Local, null, calendar.At(c.StartedAt)),
        })];
    }

    [McpServerTool(Name = "save_extraction")]
    [Description("Save notes and to-dos for a conversation. extraction_json must match get_extraction_guide's json_schema.")]
    public ImportResult SaveExtraction(long conversationId, string extractionJson) =>
        importer.Import(conversationId, ExtractionJson.Parse(extractionJson), ItemOrigin.Assistant);

    /// <summary>For tools that only read: Claude Code itself is the model, so no model is called here.</summary>
    private sealed class NoModel : INoteModel
    {
        public static readonly NoModel Instance = new();

        public string Name => "none";

        public Task<ModelAnswer> ExtractAsync(string systemPrompt, string input, System.Text.Json.Nodes.JsonObject schema, CancellationToken cancellationToken) =>
            throw new NotSupportedException("No model in the MCP server: the MCP client is the model.");
    }

    private static DateOnly Day(string day) =>
        string.IsNullOrWhiteSpace(day) ? DateOnly.FromDateTime(DateTime.Now) : DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}
