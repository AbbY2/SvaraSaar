using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using SvaraSaar.Ai;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Tests;

internal sealed class FakeNoteModel(Func<string, string> answer) : INoteModel
{
    public List<string> Inputs { get; } = [];

    public string Name => "fake";

    public Task<ModelAnswer> ExtractAsync(string systemPrompt, string input, JsonObject schema, CancellationToken cancellationToken)
    {
        Inputs.Add(input);
        return Task.FromResult(new ModelAnswer(answer(input), 100, 50));
    }
}

internal sealed class FakeChatClient(string reply) : IChatClient
{
    public ChatOptions? LastOptions { get; private set; }

    public List<ChatMessage> LastMessages { get; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        LastOptions = options;
        LastMessages.AddRange(messages);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)) { Usage = new UsageDetails { InputTokenCount = 7, OutputTokenCount = 3 } });
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

public sealed class NotesTests : IDisposable
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 11, 0, 0, TimeSpan.FromHours(5.5));
    private static readonly SvaraSaarSettings Settings = new() { Notes = new NotesSettings { MyName = "Abby", Projects = ["CRM"] } };

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _db;
    private readonly ConversationStore _conversations;
    private readonly NotesStore _notes;
    private readonly ExtractionImporter _importer;

    public NotesTests()
    {
        Directory.CreateDirectory(_dir);
        _db = SvaraSaarDatabase.Open(Path.Combine(_dir, "n.db"), "k");
        _conversations = new ConversationStore(_db, Settings.Conversations, Zone);
        _notes = new NotesStore(_db);
        _importer = new ExtractionImporter(_conversations, _notes, Settings, Zone);
    }

    public void Dispose()
    {
        _db.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private long Conversation(DateTimeOffset at, params string[] lines)
    {
        long id = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            id = _conversations.AddSegment(new NewSegment(at.AddSeconds(i * 10), at.AddSeconds((i * 10) + 8),
                i % 2 == 0 ? AudioSourceKind.Call : AudioSourceKind.Me, lines[i])).ConversationId;
        }

        _conversations.CloseIdle(at.AddHours(1));
        return id;
    }

    private static string Extraction(string category = "work", string todoTitle = "Fix lead import duplicate check",
        string quote = "same email se do lead ban rahe hain", string priority = "P0-1", string? todoSameAs = null,
        string? topicSameAs = null, string topicTitle = "Lead import duplicates") => $$"""
        {"conversation":{"title":"Lead import bug","summary":"Duplicate leads.","people":["Meera","Abby"],"project":"CRM","category":"{{category}}"},
         "topics":[{"title":"{{topicTitle}}","same_as":{{(topicSameAs is null ? "null" : $"\"{topicSameAs}\"")}},"summary":"Fix planned.","points":["Meera: same email creates two leads."]}],
         "notes":[{"type":"bug_explanation","project":"CRM","topic":"{{topicTitle}}","title":"Lead import creates duplicates","problem":"Two leads per email.",
                   "root_cause":"Case-sensitive compare","fix":"Planned: compare lower case","modules_or_files":["LeadImportService"],"how_to_verify":null,
                   "what":null,"why":null,"acceptance_criteria":[],"screens_apis_db":[],"decision":null,"by_whom":null,"reason":null,"text":null,
                   "question":null,"waiting_on":null,"evidence_quote":"{{quote}}"}],
         "todos":[{"title":"{{todoTitle}}","detail":"Case-insensitive compare.","kind":"bug_fix","priority":"{{priority}}","owner":"me",
                   "due":"2026-11-10","project":"CRM","topic":"{{topicTitle}}","status":"open","same_as":{{(todoSameAs is null ? "null" : $"\"{todoSameAs}\"")}},
                   "evidence_quote":"{{quote}}","confidence":0.9}]}
        """;

    private const string Line1 = "lead import mein duplicate check nahi ho raha, same email se do lead ban rahe hain";
    private const string Line2 = "haan main LeadImportService mein fix kar dunga";

    [Fact]
    public void Work_extraction_creates_topic_note_and_todo_with_checked_evidence()
    {
        var conv = Conversation(T0, Line1, Line2);
        var r = _importer.Import(conv, ExtractionJson.Parse(Extraction()), ItemOrigin.Ai);

        Assert.Equal(new ImportResult(conv, ConversationCategory.Work, false, 1, 1, 0), r);
        var todo = Assert.Single(_notes.ListTodos());
        Assert.Equal(("P0-1", 0.9, new DateOnly(2026, 11, 10)), (todo.Priority, todo.Confidence, todo.Due!.Value));
        Assert.NotNull(todo.TopicId);
        var note = Assert.Single(_notes.ListNotes());
        Assert.True(note.EvidenceFound);
        Assert.Contains("LeadImportService", note.BodyJson, StringComparison.Ordinal);
        Assert.Equal(ConversationStatus.Processed, _conversations.GetConversation(conv)!.Status);
        var topic = _notes.GetTopicDetail(todo.TopicId!.Value)!;
        Assert.Equal(["Meera: same email creates two leads."], Assert.Single(topic.Updates).Points);
    }

    [Fact]
    public void Missing_quote_lowers_confidence()
    {
        var conv = Conversation(T0, Line1, Line2);
        _importer.Import(conv, ExtractionJson.Parse(Extraction(quote: "invoice API is timing out badly")), ItemOrigin.Ai);
        Assert.Equal(0.9 * 0.6, Assert.Single(_notes.ListTodos()).Confidence, 6);
        Assert.False(Assert.Single(_notes.ListNotes()).EvidenceFound);
    }

    /// <summary>What Qwen 3.5 2B did on this PC: copied open to-dos from the prompt's context and repeated items.</summary>
    [Fact]
    public void Copied_todos_are_not_mentioned_again_and_repeats_count_once()
    {
        var first = Conversation(T0, Line1, Line2);
        _importer.Import(first, ExtractionJson.Parse(Extraction()), ItemOrigin.Ai);
        var second = Conversation(T0.AddHours(3), "invoice API ka timeout fix karke Friday tak QA ko bhej dena", "haan main bhej dunga");
        const string real = """{"title":"Send invoice API fix to QA","owner":"me","kind":"bug_fix","priority":"P1","status":"open","evidence_quote":"Friday tak QA ko bhej dena","confidence":0.9}""";
        var answer = SchemaFit.Fit($$"""
            {"conversation":{"title":"Invoice API","summary":"Fix by Friday","category":"work","project":"CRM"},
             "todos":[{"title":"Fix lead import duplicate check","evidence_quote":"same email se do lead ban rahe hain","confidence":0.9},
                      {{real}}, {{real}}, {{real}}]}
            """, ExtractionSchema.Build(Settings.Notes.Projects));

        var r = _importer.Import(second, ExtractionJson.Parse(answer), ItemOrigin.Ai);

        Assert.Equal((1, 0), (r.TodosAdded, r.TodosUpdated));               // the copy updates nothing; three repeats add one
        Assert.Equal(["Fix lead import duplicate check", "Send invoice API fix to QA"], _notes.ListTodos().Select(t => t.Title).Order());
    }

    [Fact]
    public void Small_models_keep_only_items_backed_by_the_transcript()
    {
        var conv = Conversation(T0, Line1, Line2);
        var r = _importer.Import(conv, ExtractionJson.Parse(Extraction(quote: "invoice API is timing out badly")), ItemOrigin.Ai, requireEvidence: true);
        Assert.Equal((0, 0), (r.Notes, r.TodosAdded));
        Assert.Empty(_notes.ListTodos());

        _importer.Import(conv, ExtractionJson.Parse(Extraction()), ItemOrigin.Ai, requireEvidence: true);   // the quote is in the transcript
        Assert.Equal(0.9, Assert.Single(_notes.ListTodos()).Confidence, 6);
        Assert.Single(_notes.ListNotes());

        // No quote at all (small models often leave it out): kept, but unsure.
        _importer.Import(conv, ExtractionJson.Parse(Extraction(quote: "")), ItemOrigin.Ai, requireEvidence: true);
        Assert.Equal(0.9 * 0.6, Assert.Single(_notes.ListTodos()).Confidence, 6);
        Assert.False(Assert.Single(_notes.ListNotes()).EvidenceFound);
    }

    [Fact]
    public void Editing_a_todo_changes_every_field_and_logs_what_changed()
    {
        var conv = Conversation(T0, Line1, Line2);
        _importer.Import(conv, ExtractionJson.Parse(Extraction()), ItemOrigin.Ai);
        var t = Assert.Single(_notes.ListTodos());

        var edited = _notes.UpdateTodo(t.Id, new TodoChange(Title: "Fix duplicate leads", Detail: "Lower-case both emails", Owner: "Meera",
            Project: "Other", Priority: "P1", ClearDue: true), null, byUser: true)!;

        Assert.Equal(("Fix duplicate leads", "Lower-case both emails", "Meera", "Other", "P1"), (edited.Title, edited.Detail, edited.Owner, edited.Project, edited.Priority));
        Assert.Null(edited.Due);
        Assert.True(edited.EditedByUser);
        Assert.False(edited.IsMine);                                                // now waiting on Meera
        var log = _notes.ReadLog(t.Id).Last().Text;
        Assert.StartsWith("edited: title (was \"Fix lead import duplicate check\")", log, StringComparison.Ordinal);
        Assert.Contains("owner me -> Meera", log, StringComparison.Ordinal);
        Assert.Contains("no due date", log, StringComparison.Ordinal);

        var same = _notes.UpdateTodo(t.Id, new TodoChange(Title: "  "), null, byUser: true)!;   // an empty title is ignored, not saved
        Assert.Equal("Fix duplicate leads", same.Title);
    }

    [Fact]
    public void A_removed_todo_stays_removed_when_the_notes_are_made_again()
    {
        var conv = Conversation(T0, Line1, Line2);
        _importer.Import(conv, ExtractionJson.Parse(Extraction()), ItemOrigin.Ai);
        var t = Assert.Single(_notes.ListTodos());
        _notes.UpdateTodo(t.Id, new TodoChange(Status: TodoStatus.Dropped), "removed by you", byUser: true);
        Assert.Empty(_notes.ListTodos());

        var r = _importer.Import(conv, ExtractionJson.Parse(Extraction()), ItemOrigin.Ai);
        Assert.Equal(0, r.TodosAdded);
        Assert.Empty(_notes.ListTodos());
        Assert.Single(_notes.ListTodos(TodoStatus.Dropped));
    }

    [Fact]
    public void Reprocessing_replaces_untouched_items_but_keeps_user_edits()
    {
        var conv = Conversation(T0, Line1, Line2);
        _importer.Import(conv, ExtractionJson.Parse(Extraction()), ItemOrigin.Ai);
        Assert.Single(_notes.ListTodos());

        _importer.Import(conv, ExtractionJson.Parse(Extraction()), ItemOrigin.Ai);
        var again = Assert.Single(_notes.ListTodos());                           // untouched: replaced, not duplicated
        Assert.Single(_notes.ListNotes());

        _notes.UpdateTodo(again.Id, new TodoChange(Stage: TodoStage.Doing), "started", byUser: true);
        _importer.Import(conv, ExtractionJson.Parse(Extraction(todoTitle: "Something completely different here")), ItemOrigin.Ai);
        var todos = _notes.ListTodos();
        Assert.Equal(2, todos.Count);                                            // the edited one survived
        Assert.Contains(todos, t => t.Id == again.Id && t.Stage == TodoStage.Doing && t.EditedByUser);
    }

    [Fact]
    public void Saving_the_same_assistant_extraction_twice_does_not_duplicate()
    {
        // Found live: Claude Code re-saving a conversation over MCP left two copies of each note.
        var conv = Conversation(T0, Line1, Line2);
        _importer.Import(conv, ExtractionJson.Parse(Extraction()), ItemOrigin.Assistant);
        _importer.Import(conv, ExtractionJson.Parse(Extraction()), ItemOrigin.Assistant);
        Assert.Single(_notes.ListNotes());
        Assert.Single(_notes.ListTodos());
        Assert.Single(_notes.GetTopicDetail(_notes.ListTodos()[0].TopicId!.Value)!.Updates);
    }

    [Fact]
    public void Same_todo_in_a_later_call_is_updated_not_duplicated()
    {
        var c1 = Conversation(T0, Line1, Line2);
        _importer.Import(c1, ExtractionJson.Parse(Extraction(priority: "none")), ItemOrigin.Ai);
        var todo = Assert.Single(_notes.ListTodos());

        var c2 = Conversation(T0.AddHours(2), "lead import wala fix kab tak hoga, P0-1 hai", "aaj shaam tak");
        var r = _importer.Import(c2, ExtractionJson.Parse(Extraction(todoTitle: "Fix the lead import duplicate check", quote: "lead import wala fix kab tak hoga",
            todoSameAs: todo.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), topicSameAs: todo.TopicId!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))), ItemOrigin.Ai);

        Assert.Equal((0, 1), (r.TodosAdded, r.TodosUpdated));
        var updated = Assert.Single(_notes.ListTodos());
        Assert.Equal("P0-1", updated.Priority);                                  // filled from the later call
        Assert.False(updated.EditedByUser);                                      // automatic update, still replaceable
        Assert.Contains(_notes.ReadLog(updated.Id), l => l.Text.StartsWith("Mentioned again 13:00", StringComparison.Ordinal));
        Assert.Equal(2, _notes.GetTopicDetail(updated.TopicId!.Value)!.Updates.Count);   // same topic, two dated sections
    }

    [Fact]
    public void Personal_talk_is_skipped_and_keeps_nothing()
    {
        var conv = Conversation(T0, "kal doctor ke paas jaana hai", "theek hai");
        var r = _importer.Import(conv, ExtractionJson.Parse(Extraction(category: "personal")), ItemOrigin.Ai);
        Assert.True(r.Skipped);
        Assert.Empty(_notes.ListTodos());
        Assert.Empty(_notes.ListNotes());
        Assert.Equal(ConversationStatus.Skipped, _conversations.GetConversation(conv)!.Status);
    }

    [Fact]
    public async Task Processor_skips_short_talk_without_the_model_and_logs_runs()
    {
        var shortTalk = Conversation(T0, "hello", "hi");
        var work = Conversation(T0.AddHours(1), Line1, Line2, Line1 + " " + Line2, Line2 + " aur QA pe deploy kar dena kal tak");
        var model = new FakeNoteModel(_ => Extraction());
        var processor = new NotesProcessor(_conversations, _notes, Settings, model, Zone);

        var summary = await processor.ProcessPendingAsync(null, TestContext.Current.CancellationToken);

        Assert.Empty(summary.Failed);
        Assert.Equal(2, summary.Processed.Count);
        Assert.True(summary.Processed.Single(p => p.ConversationId == shortTalk).Skipped);
        var input = Assert.Single(model.Inputs);                                 // only the work conversation went to the model
        Assert.Contains("<transcript>", input, StringComparison.Ordinal);
        Assert.Contains(Line1, input, StringComparison.Ordinal);
        Assert.Equal(ConversationStatus.Processed, _conversations.GetConversation(work)!.Status);
    }

    [Fact]
    public async Task Bad_model_answer_marks_the_conversation_as_error()
    {
        var conv = Conversation(T0, Line1, Line2, Line1, Line2);
        var processor = new NotesProcessor(_conversations, _notes, Settings, new FakeNoteModel(_ => "not json"), Zone);
        var summary = await processor.ProcessPendingAsync(null, TestContext.Current.CancellationToken);
        Assert.Equal(conv, Assert.Single(summary.Failed).ConversationId);
        Assert.Equal(ConversationStatus.Error, _conversations.GetConversation(conv)!.Status);
    }

    [Fact]
    public void Long_call_parts_merge_into_one_topic()
    {
        var a = ExtractionJson.Parse(Extraction());
        var b = ExtractionJson.Parse(Extraction(topicTitle: "Lead import duplicate"));
        var merged = NotesProcessor.MergeParts([a, b with { Topics = [b.Topics[0] with { Points = ["Abby: the fix goes to QA tomorrow."] }] }]);
        var topic = Assert.Single(merged.Topics);
        Assert.Equal(2, topic.Points.Count);
        Assert.Equal(2, merged.Todos.Count);
    }

    [Fact]
    public async Task Chat_client_model_asks_for_the_json_schema()
    {
        using var fake = new FakeChatClient("{\"ok\":true}");
        using var model = new ChatClientNoteModel(fake, "fake");
        var answer = await model.ExtractAsync("system", "input", ExtractionSchema.Build(["CRM"]), TestContext.Current.CancellationToken);

        Assert.Equal(("{\"ok\":true}", 7L, 3L), (answer.Json, answer.InputTokens!.Value, answer.OutputTokens!.Value));
        Assert.IsType<ChatResponseFormatJson>(fake.LastOptions?.ResponseFormat);
        Assert.Equal([ChatRole.System, ChatRole.User], fake.LastMessages.Select(m => m.Role));
    }

    [Fact]
    public void Schema_is_strict_everywhere()
    {
        static void Check(JsonNode? node)
        {
            if (node is not JsonObject o)
            {
                return;
            }

            if (o["type"]?.ToString() == "object")
            {
                Assert.False(o["additionalProperties"]!.GetValue<bool>());
                var props = o["properties"]!.AsObject().Select(p => p.Key).Order().ToList();
                Assert.Equal(props, o["required"]!.AsArray().Select(r => r!.ToString()).Order().ToList());
            }

            foreach (var (_, child) in o)
            {
                Check(child);
            }
        }

        var schema = ExtractionSchema.Build(["CRM"]);
        Check(schema);
        Assert.Contains("CRM", schema.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Prompt_fills_name_profile_and_projects()
    {
        var text = ExtractionPrompt.System(Settings.Notes);
        Assert.Contains("of Abby", text, StringComparison.Ordinal);
        Assert.Contains("CRM, Personal, Other", text, StringComparison.Ordinal);
        Assert.DoesNotContain("{{", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Handoff_lists_todos_topics_and_notes()
    {
        var conv = Conversation(T0, Line1, Line2);
        _importer.Import(conv, ExtractionJson.Parse(Extraction()), ItemOrigin.Ai);
        var page = new DailyHandoff(_conversations, _notes, Zone).Build(new DateOnly(2026, 11, 9));

        Assert.Contains("## My to-dos (1 open)", page, StringComparison.Ordinal);
        Assert.Contains("[P0-1] Fix lead import duplicate check", page, StringComparison.Ordinal);
        Assert.Contains("### TOPIC", page, StringComparison.Ordinal);
        Assert.Contains("- Meera: same email creates two leads.", page, StringComparison.Ordinal);
        Assert.Contains("## Bug explanations", page, StringComparison.Ordinal);
        Assert.Contains("**Root cause:** Case-sensitive compare", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_file_keeps_defaults_for_missing_keys()
    {
        var path = Path.Combine(_dir, "settings.json");
        Assert.Equal(new SvaraSaarSettings().Notes.MyName, SettingsFile.Load(path).Notes.MyName);   // written on first load
        File.WriteAllText(path, """{ "notes": { "myName": "Abby", "engine": "openAiCompatible", "endpoint": "http://localhost:5273/v1" } }""");
        var loaded = SettingsFile.Load(path);
        Assert.Equal(("Abby", NotesEngine.OpenAiCompatible), (loaded.Notes.MyName, loaded.Notes.Engine));
        Assert.Equal(4, loaded.Conversations.GapMinutes);
        Assert.Contains(DayOfWeek.Monday, loaded.Schedule.WorkDays);
    }

    [Fact]
    public void Settings_file_round_trips_everything_it_writes()
    {
        var path = Path.Combine(_dir, "full.json");
        var custom = new SvaraSaarSettings
        {
            Notes = new NotesSettings { Engine = NotesEngine.OpenAiCompatible, Endpoint = new Uri("http://localhost:11434/v1"), Projects = ["CRM", "ERP"] },
            Schedule = new ScheduleSettings { WorkDays = [DayOfWeek.Monday, DayOfWeek.Friday] },
        };
        SettingsFile.Save(path, custom);
        var back = SettingsFile.Load(path);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Friday], back.Schedule.WorkDays);
        Assert.Equal(["CRM", "ERP"], back.Notes.Projects);
        Assert.Equal(custom.Notes.Endpoint, back.Notes.Endpoint);
        Assert.Equal(custom.Schedule.WorkHours, back.Schedule.WorkHours);
        SettingsFile.Load(Path.Combine(_dir, "defaults.json"));                   // written with defaults ...
        var reread = SettingsFile.Load(Path.Combine(_dir, "defaults.json")).Capture;                           // ... and read back
        var defaults = new SvaraSaarSettings().Capture;
        Assert.Equal((defaults.VadOnThreshold, defaults.MinSpeechMs, defaults.SilenceEndMs, defaults.MaxClipSeconds, defaults.MeetingAwareOnly),
            (reread.VadOnThreshold, reread.MinSpeechMs, reread.SilenceEndMs, reread.MaxClipSeconds, reread.MeetingAwareOnly));
        Assert.Equal(defaults.ExtraCallApps, reread.ExtraCallApps);
    }

    [Fact]
    public void Secrets_round_trip_encrypted()
    {
        var path = Path.Combine(_dir, "secrets.dpapi");
        var store = new SecretStore(path);
        store.Set("openai", "sk-test-123");
        Assert.Equal("sk-test-123", store.Get("openai"));
        Assert.DoesNotContain("sk-test", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)), StringComparison.Ordinal);
        store.Set("openai", null);
        Assert.Null(store.Get("openai"));
    }
}
