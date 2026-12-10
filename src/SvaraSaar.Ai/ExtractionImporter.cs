using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Core.Text;
using SvaraSaar.Data;

namespace SvaraSaar.Ai;

public sealed record ImportResult(long ConversationId, ConversationCategory Category, bool Skipped, int Notes, int TodosAdded, int TodosUpdated);

/// <summary>
/// Saves one conversation's extraction, from any model or from Claude Code over MCP. Re-processing first
/// removes this conversation's AI-made items that nobody edited. Then:
/// <list type="bullet">
/// <item>non-work talk is marked skipped (office-only mode) and keeps nothing;</item>
/// <item>each topic continues an existing card (by id, same title, or a similar recent title) and gets a new dated section;</item>
/// <item>notes are checked against the transcript; the same note from the next part of a long call is merged, not repeated;</item>
/// <item>to-dos are de-duplicated against open ones; a repeat adds a "mentioned again" log line and may fill a missing priority or due date;</item>
/// <item>confidence drops when the evidence quote is not found in the transcript.</item>
/// </list>
/// </summary>
public sealed class ExtractionImporter(ConversationStore conversations, NotesStore notes, SvaraSaarSettings settings, TimeZoneInfo? zone = null)
{
    private readonly TimeZoneInfo _zone = zone ?? TimeZoneInfo.Local;

    public ImportResult Import(long conversationId, ExtractionResult data, ItemOrigin origin, bool force = false, bool requireEvidence = false)
    {
        ArgumentNullException.ThrowIfNull(data);
        var conv = conversations.GetConversation(conversationId) ?? throw new KeyNotFoundException($"conversation {conversationId} not found");
        if (data.Conversation is null)
        {
            throw new ArgumentException("extraction must have a 'conversation' object", nameof(data));
        }

        var transcript = conversations.Transcript(conversationId);
        var day = conv.LocalDay;
        notes.DeleteAutoNotesFor(conversationId);
        notes.DeleteAutoTodosFor(conversationId);
        notes.DeleteTopicUpdatesFor(conversationId);

        var meta = data.Conversation;
        var category = EnumNames.Parse<ConversationCategory>(meta.Category) ?? ConversationCategory.Work;
        var project = Project(meta.Project);
        var people = meta.People ?? [];
        if (settings.Conversations.OfficeOnly && category != ConversationCategory.Work && !force)
        {
            conversations.SaveResult(conversationId, Trim(meta.Title, 120), meta.Summary ?? "", people, project, category, ConversationStatus.Skipped, []);
            if (settings.Notes.DeleteNonWorkText)
            {
                conversations.DeleteTranscript(conversationId);
            }

            return new ImportResult(conversationId, category, true, 0, 0, 0);
        }

        var (topicIds, points) = SaveTopics(conversationId, day, data.Topics ?? [], project, people);
        long? TopicFor(string? title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            var key = TextMatching.Normalize(title);
            if (topicIds.TryGetValue(key, out var id))
            {
                return id;
            }

            var best = topicIds.MaxBy(kv => TextMatching.Similar(kv.Key, key));
            return best.Key is not null && TextMatching.Similar(best.Key, key) >= 0.6 ? best.Value : null;
        }

        var noteCount = SaveNotes(conversationId, day, data.Notes ?? [], transcript, origin, TopicFor, requireEvidence);
        var (added, updated) = SaveTodos(conv, data.Todos ?? [], transcript, origin, TopicFor, requireEvidence);
        conversations.SaveResult(conversationId, Trim(meta.Title, 120), meta.Summary ?? "", people, project, category, ConversationStatus.Processed, points);
        return new ImportResult(conversationId, category, false, noteCount, added, updated);
    }

    private (Dictionary<string, long> Ids, List<string> Points) SaveTopics(long conversationId, DateOnly day, IReadOnlyList<TopicDraft> topics, string project, IReadOnlyList<string> people)
    {
        var ids = new Dictionary<string, long>();
        var allPoints = new List<string>();
        foreach (var t in topics)
        {
            var title = (t.Title ?? "").Trim();
            var points = (t.Points ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
            if (title.Length == 0 || (points.Count == 0 && string.IsNullOrWhiteSpace(t.Summary)))
            {
                continue;
            }

            Topic? topic = null;
            if (long.TryParse((t.SameAs ?? "").TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out var sameId))
            {
                topic = notes.GetTopic(sameId);
            }

            topic ??= notes.FindTopic(title, project)
                      ?? notes.RecentTopics(60).FirstOrDefault(r => TextMatching.Similar(r.Title, title) >= settings.Matching.TopicContinue);
            var topicId = topic?.Id ?? notes.CreateTopic(Trim(title, 120), project, day);
            notes.AddTopicUpdate(topicId, day, conversationId, t.Summary ?? "", points, people);
            ids[TextMatching.Normalize(title)] = topicId;
            if (topic is not null)
            {
                ids[TextMatching.Normalize(topic.Title)] = topicId;
            }

            allPoints.AddRange(points.Select(p => $"{topic?.Title ?? title}: {p}"));
        }

        return (ids, allPoints);
    }

    private int SaveNotes(long conversationId, DateOnly day, IReadOnlyList<NoteDraft> drafts, string transcript, ItemOrigin origin, Func<string?, long?> topicFor, bool requireEvidence)
    {
        var count = 0;
        foreach (var n in drafts)
        {
            if (EnumNames.Parse<NoteType>(n.Type) is not { } type)
            {
                continue;
            }

            var body = Body(n);
            if (type == NoteType.Info && body["text"] is null && body["what"] is null && !string.IsNullOrWhiteSpace(n.EvidenceQuote))
            {
                body["text"] = n.EvidenceQuote;   // the model left the content empty: keep at least what was heard
            }

            var title = FirstText(n.Title, type == NoteType.Decision ? n.Decision : null, type == NoteType.Question ? n.Question : null) ?? EnumNames.ToText(type);
            var found = TextMatching.QuoteFound(n.EvidenceQuote, transcript, settings.Matching.EvidenceQuote);
            if (requireEvidence && !found && !string.IsNullOrWhiteSpace(n.EvidenceQuote))
            {
                continue;   // a small model "quoted" words nobody said: copied or made up
            }

            var topicId = topicFor(n.Topic);

            // The same note from another part of the same long talk: merge instead of repeating it.
            var same = notes.ListNotes(day, type)
                .Where(x => x.ConversationId != conversationId && x.Origin != ItemOrigin.Manual && !x.EditedByUser)
                .Select(x => (Note: x, Score: TextMatching.Similar(x.Title, title)))
                .Where(x => x.Score >= 0.6)
                .OrderByDescending(x => x.Score)
                .Select(x => x.Note)
                .FirstOrDefault();
            if (same is not null)
            {
                var merged = Merge(JsonNode.Parse(same.BodyJson)?.AsObject() ?? [], body);
                notes.UpdateNoteBody(same.Id, merged.ToJsonString(), topicId);
                continue;
            }

            notes.AddNote(new Note(0, day, type, Trim(title, 200), body.ToJsonString(), Project(n.Project), conversationId, topicId,
                n.EvidenceQuote, found, Origin: origin));
            count++;
        }

        return count;
    }

    private (int Added, int Updated) SaveTodos(Conversation conv, IReadOnlyList<TodoDraft> drafts, string transcript, ItemOrigin origin, Func<string?, long?> topicFor, bool requireEvidence)
    {
        int added = 0, updated = 0;
        var open = notes.ListTodos(TodoStatus.Open).ToList();
        var heardAt = TimeZoneInfo.ConvertTime(conv.StartedAt, _zone).ToString("HH:mm", CultureInfo.InvariantCulture);
        var touched = new HashSet<long>();
        // To-dos you removed from this talk stay removed when its notes are made again.
        var removed = notes.ListTodos(TodoStatus.Dropped).Where(d => d.ConversationId == conv.Id).Select(d => d.Title).ToList();
        foreach (var t in drafts)
        {
            var title = (t.Title ?? "").Trim();
            if (title.Length == 0)
            {
                continue;
            }

            var confidence = Math.Clamp(t.Confidence, 0, 1);
            var hasQuote = !string.IsNullOrWhiteSpace(t.EvidenceQuote);
            var proven = hasQuote && TextMatching.QuoteFound(t.EvidenceQuote, transcript, settings.Matching.EvidenceQuote);
            if (hasQuote && !proven)
            {
                confidence *= settings.Matching.MissingEvidencePenalty;   // the quote is not in the transcript: trust it less
            }

            if (requireEvidence && hasQuote && !proven)
            {
                continue;   // a small model "quoted" words nobody said: copied from the context or made up
            }

            if (requireEvidence && !hasQuote)
            {
                confidence *= settings.Matching.MissingEvidencePenalty;   // no quote at all from a small model: unsure
            }

            Todo? same = null;
            if (long.TryParse((t.SameAs ?? "").TrimStart('#', 'T'), NumberStyles.None, CultureInfo.InvariantCulture, out var sameId))
            {
                same = notes.GetTodo(sameId) is { Status: TodoStatus.Open } s ? s : null;
            }

            same ??= open.FirstOrDefault(o => TextMatching.Similar(o.Title, title) >= settings.Matching.SameTodo);
            var priority = Priorities.IsValid(t.Priority) ? t.Priority : Priorities.None;
            var due = DateOnly.TryParseExact(t.Due, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateOnly?)null;
            var topicId = topicFor(t.Topic);
            var done = string.Equals(t.Status, "done", StringComparison.OrdinalIgnoreCase);

            if (same is not null)
            {
                // "Mentioned again" only when this talk really says it (a model can copy an open to-do from the
                // context), and only once per talk however often the answer repeats it.
                if ((hasQuote && !proven) || (requireEvidence && !proven) || !touched.Add(same.Id))
                {
                    continue;
                }

                var change = new TodoChange(
                    Status: done ? TodoStatus.Done : null,
                    Priority: priority != Priorities.None && same.Priority == Priorities.None ? priority : null,
                    Due: due is not null && same.Due is null ? due : null,
                    TopicId: same.TopicId is null ? topicId : null);
                notes.UpdateTodo(same.Id, change, $"Mentioned again {heardAt}: {FirstText(t.EvidenceQuote, title)}", byUser: false);
                updated++;
                continue;
            }

            if (done || removed.Any(r => TextMatching.Similar(r, title) >= settings.Matching.SameTodo))
            {
                continue;   // started and finished in the same breath, or one you removed: nothing to track
            }

            var todo = notes.AddTodo(new Todo(0, conv.LocalDay, Trim(title, 200), t.Detail ?? "", EnumNames.Parse<TodoKind>(t.Kind) ?? TodoKind.Other,
                priority, string.IsNullOrWhiteSpace(t.Owner) ? "me" : t.Owner.Trim(), due, Project(t.Project), TodoStatus.Open,
                Confidence: confidence, Evidence: t.EvidenceQuote, ConversationId: conv.Id, TopicId: topicId, Origin: origin));
            open.Add(todo);
            touched.Add(todo.Id);
            added++;
        }

        return (added, updated);
    }

    /// <summary>The note's own fields: everything with a value except the common ones.</summary>
    private static JsonObject Body(NoteDraft n)
    {
        var body = new JsonObject();
        void Put(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                body[key] = value.Trim();
            }
        }

        void PutList(string key, IReadOnlyList<string>? values)
        {
            var list = (values ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            if (list.Count > 0)
            {
                body[key] = new JsonArray([.. list.Select(v => (JsonNode)v)]);
            }
        }

        Put("problem", n.Problem);
        Put("root_cause", n.RootCause);
        Put("fix", n.Fix);
        PutList("modules_or_files", n.ModulesOrFiles);
        Put("how_to_verify", n.HowToVerify);
        Put("what", n.What);
        Put("why", n.Why);
        PutList("acceptance_criteria", n.AcceptanceCriteria);
        PutList("screens_apis_db", n.ScreensApisDb);
        Put("decision", n.Decision);
        Put("by_whom", n.ByWhom);
        Put("reason", n.Reason);
        Put("text", n.Text);
        Put("question", n.Question);
        Put("waiting_on", n.WaitingOn);
        return body;
    }

    /// <summary>Keep the old note, fill its gaps from the new one, join lists; a real fix replaces a "Planned:" one.</summary>
    internal static JsonObject Merge(JsonObject old, JsonObject add)
    {
        var result = JsonNode.Parse(old.ToJsonString())!.AsObject();
        foreach (var (key, value) in add)
        {
            if (value is null)
            {
                continue;
            }

            if (value is JsonArray list)
            {
                var existing = result[key] as JsonArray ?? [];
                var seen = existing.Select(x => x?.ToString()).ToHashSet();
                var joined = new JsonArray([.. existing.Select(x => x?.DeepClone())]);
                foreach (var item in list.Where(x => seen.Add(x?.ToString())))
                {
                    joined.Add(item?.DeepClone());
                }

                result[key] = joined;
            }
            else if (result[key] is null)
            {
                result[key] = value.DeepClone();
            }
            else if (key == "fix" && result[key]!.ToString().StartsWith("Planned", StringComparison.OrdinalIgnoreCase)
                     && !value.ToString().StartsWith("Planned", StringComparison.OrdinalIgnoreCase))
            {
                result[key] = value.DeepClone();
            }
        }

        result["merged_from"] = (result["merged_from"]?.GetValue<int>() ?? 1) + 1;
        return result;
    }

    private string Project(string? name)
    {
        var known = settings.Notes.Projects.Concat(["Personal", "Other"]);
        return known.FirstOrDefault(p => string.Equals(p, name?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "Other";
    }

    private static string? FirstText(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static string Trim(string? s, int max) => (s ?? "").Length <= max ? s ?? "" : s![..max];
}
