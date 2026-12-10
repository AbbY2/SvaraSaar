using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using SvaraSaar.Core.Model;
using SvaraSaar.Data;

namespace SvaraSaar.Ai;

/// <summary>
/// One Markdown page per day for the user and their AI assistant: what to do (with evidence), what others
/// owe, what got done, every point per topic, then the knowledge notes and the conversation list.
/// Personal items are left out.
/// </summary>
public sealed class DailyHandoff(ConversationStore conversations, NotesStore notes, TimeZoneInfo? zone = null, EventLog? events = null)
{
    private static readonly (NoteType Type, string Title)[] NoteSections =
    [
        (NoteType.BugExplanation, "Bug explanations"), (NoteType.FeatureRequirement, "Feature requirements"),
        (NoteType.Decision, "Decisions"), (NoteType.Question, "Open questions"), (NoteType.Info, "Good to know"),
    ];

    private readonly TimeZoneInfo _zone = zone ?? TimeZoneInfo.Local;

    public string Build(DateOnly day)
    {
        static bool Keep(string project) => project != "Personal";
        var sb = new StringBuilder();
        void Line(string text = "") => sb.Append(text).Append('\n');

        Line(string.Create(CultureInfo.InvariantCulture, $"# SvaraSaar hand-off: {day:yyyy-MM-dd} ({day.DayOfWeek})"));
        Line();
        Line("> Made from speech recognition, so names and words can be slightly wrong: check the quotes before acting.");
        Line("> T = to-do, N = note. When a to-do is finished, mark it done with the MCP tool `update_todo`.");

        var open = notes.ListTodos(TodoStatus.Open).Where(t => Keep(t.Project)).ToList();
        var mine = open.Where(t => t.IsMine).ToList();
        var others = open.Where(t => !t.IsMine).ToList();
        Line();
        Line($"## My to-dos ({mine.Count} open)");
        if (mine.Count == 0)
        {
            Line("_Nothing open._");
        }

        foreach (var t in mine)
        {
            var flags = new List<string>();
            if (t.Due is { } due)
            {
                flags.Add(string.Create(CultureInfo.InvariantCulture, $"due {due:yyyy-MM-dd}") + (due < day ? " ⚠ overdue" : ""));
            }

            if (t.LocalDay < day)
            {
                flags.Add(string.Create(CultureInfo.InvariantCulture, $"carried from {t.LocalDay:yyyy-MM-dd}"));
            }

            if (t.Confidence < 0.6)
            {
                flags.Add("unsure, check");
            }

            Line($"- [ ] **T{t.Id} [{t.Priority}] {t.Title}** · {t.Project} · {EnumNames.ToText(t.Kind)}" + (flags.Count > 0 ? " · " + string.Join(", ", flags) : ""));
            if (!string.IsNullOrWhiteSpace(t.Detail))
            {
                Line($"  - {t.Detail}");
            }

            if (!string.IsNullOrWhiteSpace(t.Evidence))
            {
                Line($"  - _Heard:_ “{t.Evidence}”");
            }
        }

        if (others.Count > 0)
        {
            Line();
            Line($"## Waiting on others ({others.Count})");
            foreach (var t in others)
            {
                Line(string.Create(CultureInfo.InvariantCulture, $"- T{t.Id} **{t.Owner}**: {t.Title} [{t.Priority}]") +
                     (t.Due is { } d ? string.Create(CultureInfo.InvariantCulture, $" due {d:yyyy-MM-dd}") : ""));
            }
        }

        var doneToday = notes.TodosDoneOn(day, _zone).Where(t => Keep(t.Project)).ToList();
        if (doneToday.Count > 0)
        {
            Line();
            Line($"## Done today ({doneToday.Count})");
            doneToday.ForEach(t => Line($"- [x] T{t.Id} {t.Title}"));
        }

        var midnight = day.ToDateTime(TimeOnly.MinValue);
        var dayStart = new DateTimeOffset(midnight, _zone.GetUtcOffset(midnight));
        var moments = events?.Recent(200, "moment_marked", dayStart).Where(m => m.At < dayStart.AddDays(1)).Reverse().ToList() ?? [];
        if (moments.Count > 0)
        {
            Line();
            Line($"## Moments you marked ({moments.Count})");
            foreach (var m in moments)
            {
                var at = TimeZoneInfo.ConvertTime(m.At, _zone).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                var said = conversations.LinesBefore(m.At, TimeSpan.FromSeconds(30));
                Line($"- **{at}**" + (string.IsNullOrEmpty(m.Detail) ? "" : $" ({m.Detail})") +
                     (said.Count == 0 ? ": _nothing transcribed just before_" : ": " + string.Join(" ", said.Select(l => $"{(l.Speaker.Length > 0 ? l.Speaker : l.Source == AudioSourceKind.Me ? "me" : "call")}: “{l.Text}”"))));
            }
        }

        var starred = conversations.Highlights(day: day);
        if (starred.Count > 0)
        {
            Line();
            Line($"## Key moments you starred ({starred.Count})");
            foreach (var l in starred)
            {
                var at = TimeZoneInfo.ConvertTime(l.At, _zone).ToString("HH:mm", CultureInfo.InvariantCulture);
                Line($"- **{at}** {(l.Speaker.Length > 0 ? l.Speaker : l.Source == AudioSourceKind.Me ? "me" : "call")}: “{l.Text}”");
            }
        }

        var topics = notes.TopicsTouchedOn(day).Where(t => Keep(t.Project)).ToList();
        if (topics.Count > 0)
        {
            Line();
            Line($"## Topics discussed today ({topics.Count})");
            foreach (var topic in topics)
            {
                var detail = notes.GetTopicDetail(topic.Id)!;
                var since = topic.FirstDay < day ? string.Create(CultureInfo.InvariantCulture, $", discussed since {topic.FirstDay:yyyy-MM-dd}") : "";
                Line();
                Line($"### TOPIC {topic.Id} · {topic.Title} _({topic.Project}{since})_");
                foreach (var u in detail.Updates.Where(u => u.LocalDay == day))
                {
                    if (!string.IsNullOrWhiteSpace(u.Summary))
                    {
                        Line($"**Now:** {u.Summary}");
                    }

                    foreach (var p in u.Points)
                    {
                        Line($"- {p}");
                    }
                }
            }
        }

        var dayNotes = notes.ListNotes(day).Where(n => Keep(n.Project)).ToList();
        foreach (var (type, title) in NoteSections)
        {
            var group = dayNotes.Where(n => n.Type == type).ToList();
            if (group.Count == 0)
            {
                continue;
            }

            Line();
            Line($"## {title}");
            foreach (var n in group)
            {
                Line();
                Line($"### N{n.Id} · {n.Title} _({n.Project})_");
                var body = JsonNode.Parse(n.BodyJson)?.AsObject() ?? [];
                foreach (var (key, value) in body)
                {
                    if (key == "merged_from" || value is null)
                    {
                        continue;
                    }

                    var text = value is JsonArray list ? string.Join("; ", list.Select(x => x?.ToString())) : value.ToString();
                    Line($"- **{Label(key)}:** {text}");
                }

                if (!string.IsNullOrWhiteSpace(n.Evidence))
                {
                    Line($"- _Heard:_ “{n.Evidence}”" + (n.EvidenceFound ? "" : " (quote not found in transcript)"));
                }
            }
        }

        var convs = conversations.ListConversations(day).Where(c => c.Status != ConversationStatus.Skipped && Keep(c.Project ?? "")).ToList();
        if (convs.Count > 0)
        {
            Line();
            Line("## Conversations today");
            foreach (var c in convs)
            {
                var start = TimeZoneInfo.ConvertTime(c.StartedAt, _zone).ToString("HH:mm", CultureInfo.InvariantCulture);
                var end = TimeZoneInfo.ConvertTime(c.EndedAt, _zone).ToString("HH:mm", CultureInfo.InvariantCulture);
                Line($"- {start}–{end} **{c.Title ?? "(no notes yet)"}**" + (string.IsNullOrWhiteSpace(c.Summary) ? "" : $" · {c.Summary}") + $" `conversation {c.Id}`");
            }

            var waiting = convs.Count(c => c.Status is ConversationStatus.Open or ConversationStatus.Ended or ConversationStatus.Error);
            if (waiting > 0)
            {
                Line();
                Line($"> {waiting} conversation(s) have no notes yet. In Claude Code use the `svarasaar-process` skill, or run `svarasaar notes process`.");
            }
        }

        return sb.ToString();
    }

    private static string Label(string key) => key switch
    {
        "root_cause" => "Root cause",
        "modules_or_files" => "Where",
        "how_to_verify" => "How to verify",
        "acceptance_criteria" => "Acceptance criteria",
        "screens_apis_db" => "Screens / APIs / DB",
        "by_whom" => "By",
        "waiting_on" => "Waiting on",
        _ => char.ToUpperInvariant(key[0]) + key[1..].Replace('_', ' '),
    };
}
