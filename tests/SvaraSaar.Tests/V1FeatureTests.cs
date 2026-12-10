using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using SvaraSaar.Ai;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Core.Text;
using SvaraSaar.Data;
using SvaraSaar.Integrations;

namespace SvaraSaar.Tests;

/// <summary>v1 features: redaction, retention, topic merging, templates, ask/recap, briefs, calendar, task sync.</summary>
public sealed class V1FeatureTests : IDisposable
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 11, 0, 0, TimeSpan.FromHours(5.5));
    private static readonly DateOnly Day0 = new(2026, 11, 9);
    private static readonly SvaraSaarSettings Settings = new() { Notes = new NotesSettings { MyName = "Abby", Projects = ["CRM"] } };

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _db;
    private readonly ConversationStore _conversations;
    private readonly NotesStore _notes;

    public V1FeatureTests()
    {
        Directory.CreateDirectory(_dir);
        _db = SvaraSaarDatabase.Open(Path.Combine(_dir, "v1.db"), "k");
        _conversations = new ConversationStore(_db, Settings.Conversations, Zone);
        _notes = new NotesStore(_db);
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

    private Todo AddTodo(string title, string owner = "me", long? topicId = null, DateOnly? day = null, long? conversationId = null) =>
        _notes.AddTodo(new Todo(0, day ?? Day0, title, "Detail.", TodoKind.BugFix, "P0-1", owner, null, "CRM", TodoStatus.Open,
            Evidence: "same email se do lead ban rahe hain", TopicId: topicId, ConversationId: conversationId));

    private long Topic(string title, string project, DateOnly day, string summary = "Summary.")
    {
        var id = _notes.CreateTopic(title, project, day);
        _notes.AddTopicUpdate(id, day, null, summary, ["A point."], ["Meera"]);
        return id;
    }

    // ------------------------------------------------------------------ redaction

    [Theory]
    [InlineData("mail me at meera.s@example.com please", "mail me at [email] please")]
    [InlineData("OTP hai 482913", "OTP hai [OTP]")]
    [InlineData("card 4111 1111 1111 1111 expires soon", "card [card] expires soon")]
    [InlineData("Aadhaar 2345 6789 0123 hai", "Aadhaar [Aadhaar] hai")]
    [InlineData("PAN ABCDE1234F de do", "PAN [PAN] de do")]
    [InlineData("call +91 98765 43210 now", "call [phone] now")]
    [InlineData("number 9876543210 pe", "number [phone] pe")]
    public void Redactor_masks_identifiers(string input, string expected) => Assert.Equal(expected, Redactor.Redact(input));

    [Theory]
    [InlineData("ticket 4521 is P0, meeting at 10:30")]
    [InlineData("version 2026.11.9 release")]
    [InlineData("order 123456789012345 failed")]   // 15 digits but not a valid card number
    public void Redactor_keeps_ordinary_numbers(string input) => Assert.Equal(input, Redactor.Redact(input));

    // ------------------------------------------------------------------ retention

    [Fact]
    public void Retention_drops_old_transcripts_and_finished_todos_but_keeps_open_ones()
    {
        var conv = Conversation(T0, "pehli line", "doosri line");
        var open = AddTodo("Still open", conversationId: conv);
        var done = AddTodo("Finished", conversationId: conv);
        _notes.UpdateTodo(done.Id, new TodoChange(Status: TodoStatus.Done), null, byUser: true);

        var result = Retention.Apply(_db, new PrivacySettings { KeepTranscriptDays = 90, KeepNotesDays = 0, KeepFinishedTodosDays = 180 },
            DateTimeOffset.UtcNow.AddDays(200));

        Assert.Equal(2, result.TranscriptLines);
        Assert.Equal(1, result.FinishedTodos);
        Assert.Equal("", _conversations.Transcript(conv));
        Assert.NotNull(_notes.GetTodo(open.Id));
        Assert.Null(_notes.GetTodo(done.Id));
        Assert.Contains(new EventLog(_db).Recent(10), e => e.Kind == "retention");
    }

    [Fact]
    public void Retention_with_zero_days_keeps_everything()
    {
        var conv = Conversation(T0, "pehli line");
        var result = Retention.Apply(_db, new PrivacySettings { KeepTranscriptDays = 0, KeepNotesDays = 0, KeepFinishedTodosDays = 0 },
            DateTimeOffset.UtcNow.AddYears(5));
        Assert.Equal(0, result.Total);
        Assert.Contains("pehli line", _conversations.Transcript(conv), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ topic merging

    [Fact]
    public void Merge_topics_moves_history_notes_and_todos()
    {
        var first = Topic("Lead import duplicates", "CRM", Day0.AddDays(-3), "Found.");
        var second = Topic("Duplicate leads on import", "CRM", Day0, "Fixed.");
        var todo = AddTodo("Fix duplicate check", topicId: second);

        var kept = _notes.MergeTopics(second, first);

        Assert.Equal(Day0.AddDays(-3), kept.FirstDay);
        Assert.Equal(Day0, kept.LastDay);
        Assert.Equal("Fixed.", kept.Summary);
        Assert.Null(_notes.GetTopic(second));
        Assert.Equal(first, _notes.GetTodo(todo.Id)!.TopicId);
        Assert.Equal(2, _notes.GetTopicDetail(first)!.Updates.Count);
        Assert.Throws<ArgumentException>(() => _notes.MergeTopics(first, first));
    }

    [Fact]
    public void Obvious_merge_joins_near_identical_titles_in_the_same_project_only()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var a = Topic("Lead import duplicates", "CRM", today.AddDays(-2));
        var b = Topic("Lead import duplicates.", "CRM", today);
        var other = Topic("Lead import duplicates", "HR", today);

        var result = new TopicMerger(_notes, new EventLog(_db)).MergeObvious(today: today);

        var group = Assert.Single(result.Merged);
        Assert.Equal(a, group.KeepId);
        Assert.Equal([b], group.MergeIds);
        Assert.NotNull(_notes.GetTopic(other));
        Assert.Contains(new EventLog(_db).Recent(10), e => e.Kind == "topic_merged");
    }

    [Fact]
    public async Task Model_merge_applies_groups_and_ignores_unknown_ids()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var bug = Topic("Invoice API timeout", "CRM", today.AddDays(-1));
        var fix = Topic("Raise gateway timeout to 60s", "CRM", today);
        var unrelated = Topic("Dashboard filter", "CRM", today);
        var model = new FakeNoteModel(_ => $$"""{"groups":[{"keep_id":{{bug}},"merge_ids":[{{fix}},999999,{{bug}}],"reason":"bug and its fix"}]}""");

        var result = await new TopicMerger(_notes).MergeWithModelAsync(model, CancellationToken.None);

        var group = Assert.Single(result.Merged);
        Assert.Equal([fix], group.MergeIds);
        Assert.Null(_notes.GetTopic(fix));
        Assert.NotNull(_notes.GetTopic(unrelated));
        Assert.Contains($"{unrelated}: [CRM] Dashboard filter", Assert.Single(model.Inputs), StringComparison.Ordinal);
    }

    [Fact]
    public void Model_merge_answer_with_no_groups_changes_nothing()
    {
        var a = Topic("One", "CRM", Day0);
        Assert.Empty(new TopicMerger(_notes).ApplyGroups("""{"groups":[]}""").Merged);
        Assert.NotNull(_notes.GetTopic(a));
    }

    // ------------------------------------------------------------------ templates and languages

    [Fact]
    public void Prompt_uses_template_and_spoken_language()
    {
        var text = ExtractionPrompt.System(Settings.Notes, "ta", "standup");
        Assert.Contains("Tamil and English", text, StringComparison.Ordinal);
        Assert.Contains("Daily standup", text, StringComparison.Ordinal);
        Assert.DoesNotContain("{{", text, StringComparison.Ordinal);

        var general = ExtractionPrompt.System(Settings.Notes);
        Assert.Contains("Hindi, English and Hinglish", general, StringComparison.Ordinal);
        Assert.DoesNotContain("## This meeting", general, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_template_falls_back_to_general()
    {
        Assert.Equal("general", NoteTemplates.Find("nope").Id);
        Assert.Equal("one-on-one", NoteTemplates.Find("ONE-ON-ONE").Id);
        Assert.Equal(NoteTemplates.All.Count, NoteTemplates.All.Select(t => t.Id).Distinct().Count());
    }

    // ------------------------------------------------------------------ ask the meeting, recap

    [Fact]
    public async Task Ask_flags_quotes_that_are_not_in_the_transcript()
    {
        Conversation(T0, "same email se do lead ban rahe hain", "Meera kal tak fix karegi");
        var model = new FakeNoteModel(_ => """{"answer":"Meera will fix it by tomorrow.","quotes":["Meera kal tak fix karegi","the client approved the budget"]}""");

        var answer = await new MeetingAssistant(_conversations, _notes, model, Zone).AskAsync("Who fixes the leads?", Day0, CancellationToken.None);

        Assert.Equal("Meera will fix it by tomorrow.", answer.Answer);
        Assert.Equal(["Meera kal tak fix karegi"], answer.Quotes);
        Assert.Equal(["the client approved the budget"], answer.QuotesNotFound);
        Assert.Contains("<question>Who fixes the leads?</question>", model.Inputs[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ask_on_an_empty_day_does_not_call_the_model()
    {
        var model = new FakeNoteModel(_ => throw new InvalidOperationException("should not be called"));
        var answer = await new MeetingAssistant(_conversations, _notes, model, Zone).AskAsync("Anything?", Day0, CancellationToken.None);
        Assert.Empty(answer.Quotes);
        Assert.Empty(model.Inputs);
    }

    [Fact]
    public async Task Recap_is_drafted_from_transcript_and_todos()
    {
        var conv = Conversation(T0, "same email se do lead ban rahe hain", "theek hai, kal fix karta hoon");
        AddTodo("Fix lead import duplicate check", conversationId: conv);
        var model = new FakeNoteModel(_ => """{"subject":"Lead import fix","body":"Hi all,\nWe agreed to fix it."}""");

        var draft = await new MeetingAssistant(_conversations, _notes, model, Zone).DraftRecapAsync(conv, CancellationToken.None);

        Assert.Equal("Lead import fix", draft.Subject);
        Assert.Contains("We agreed", draft.Body, StringComparison.Ordinal);
        Assert.Contains("Fix lead import duplicate check</todo>", model.Inputs[0], StringComparison.Ordinal);
        Assert.Contains("kal fix karta hoon", model.Inputs[0], StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ pre-meeting brief

    [Fact]
    public void Brief_lists_open_todos_for_the_people_attending()
    {
        var todo = AddTodo("Send the API spec", owner: "Meera");
        var meeting = new Meeting("u1", T0.AddDays(1), T0.AddDays(1).AddHours(1), "CRM sync", ["meera.sharma@example.com"], "Abby", null);

        var brief = new PreMeetingBrief(_conversations, _notes).Build(meeting, Day0.AddDays(1), Zone);

        Assert.NotNull(brief);
        Assert.StartsWith("CRM sync at 11:00 with meera, Abby", brief, StringComparison.Ordinal);
        Assert.Contains($"T{todo.Id} Send the API spec (waiting on Meera)", brief, StringComparison.Ordinal);
    }

    [Fact]
    public void Brief_is_empty_when_nothing_relates_to_the_meeting()
    {
        AddTodo("Send the API spec", owner: "Meera");
        var meeting = new Meeting("u2", T0, T0.AddHours(1), "Quarterly offsite planning", ["ravi@example.com"], null, null);
        Assert.Null(new PreMeetingBrief(_conversations, _notes).Build(meeting, Day0, Zone));
    }

    // ------------------------------------------------------------------ calendar

    private const string Ics = """
        BEGIN:VCALENDAR
        VERSION:2.0
        BEGIN:VEVENT
        UID:standup
        DTSTART;TZID=India Standard Time:20261102T100000
        DTEND;TZID=India Standard Time:20261102T101500
        RRULE:FREQ=WEEKLY;BYDAY=MO,WE;COUNT=6
        EXDATE;TZID=India Standard Time:20261104T100000
        SUMMARY:Daily standup\, CRM team
        ORGANIZER;CN="Abby Kumar":mailto:abby@example.com
        ATTENDEE;CN=Meera Shah;ROLE=REQ-PARTICIPANT:mailto:meera@example.com
        ATTENDEE:mailto:ravi@example.com
        END:VEVENT
        BEGIN:VEVENT
        UID:standup
        RECURRENCE-ID;TZID=India Standard Time:20261109T100000
        DTSTART;TZID=India Standard Time:20261109T113000
        DTEND;TZID=India Standard Time:20261109T114500
        SUMMARY:Daily standup (moved)
        END:VEVENT
        BEGIN:VEVENT
        UID:review
        DTSTART:20261110T083000Z
        DTEND:20261110T093000Z
        SUMMARY:Sprint review with a very long title that the calendar fol
         ded onto two lines
        END:VEVENT
        BEGIN:VEVENT
        UID:gone
        DTSTART:20261110T100000Z
        DTEND:20261110T110000Z
        STATUS:CANCELLED
        SUMMARY:Cancelled call
        END:VEVENT
        END:VCALENDAR
        """;

    [Fact]
    public void Ics_expands_weekly_meetings_with_exdate_moves_and_folding()
    {
        var events = IcsCalendar.Parse(Ics, new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero), Zone);

        var standups = events.Where(e => e.Uid == "standup").ToList();
        // COUNT=6 from Mon 2 Nov: 2, 4 (excluded), 9 (moved), 11, 16, 18.
        Assert.Equal(5, standups.Count);
        Assert.DoesNotContain(standups, e => e.Start.Day == 4);
        var moved = standups.Single(e => e.Start.Day == 9);
        Assert.Equal("Daily standup (moved)", moved.Title);
        Assert.Equal(new DateTimeOffset(2026, 11, 9, 11, 30, 0, TimeSpan.FromHours(5.5)), moved.Start);
        var first = standups[0];
        Assert.Equal("Daily standup, CRM team", first.Title);
        Assert.Equal(TimeSpan.FromMinutes(15), first.End - first.Start);
        Assert.Equal(["Meera Shah", "ravi@example.com"], first.Attendees);
        Assert.Equal("Abby Kumar", first.Organizer);

        var review = Assert.Single(events, e => e.Uid == "review");
        Assert.Equal("Sprint review with a very long title that the calendar folded onto two lines", review.Title);
        Assert.DoesNotContain(events, e => e.Uid == "gone");
    }

    [Fact]
    public void Ics_weekly_meeting_keeps_its_local_time_across_daylight_saving()
    {
        // 10:00 New York every Monday; US clocks go back on Sunday 1 November 2026.
        const string ics = """
            BEGIN:VCALENDAR
            BEGIN:VEVENT
            UID:ny
            DTSTART;TZID=Eastern Standard Time:20261026T100000
            DTEND;TZID=Eastern Standard Time:20261026T103000
            RRULE:FREQ=WEEKLY;BYDAY=MO
            SUMMARY:US client call
            END:VEVENT
            END:VCALENDAR
            """;
        var events = IcsCalendar.Parse(ics, new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero), Zone);

        Assert.Equal(3, events.Count);
        Assert.Equal(new DateTime(2026, 10, 26, 14, 0, 0), events[0].Start.UtcDateTime);   // EDT, UTC-4
        Assert.Equal(new DateTime(2026, 11, 2, 15, 0, 0), events[1].Start.UtcDateTime);    // EST, UTC-5
        Assert.Equal(TimeSpan.FromMinutes(30), events[1].End - events[1].Start);
    }

    [Fact]
    public void Calendar_store_finds_the_meeting_in_progress_and_upcoming_ones()
    {
        var store = new CalendarStore(_db);
        var standup = new Meeting("s", T0, T0.AddMinutes(15), "Standup", ["Meera"], null, null);
        var review = new Meeting("r", T0.AddHours(2), T0.AddHours(3), "Review", [], "Abby", "Room 4");
        store.Replace(T0.AddDays(-1), T0.AddDays(7), [standup, review]);

        Assert.Equal("Standup", store.At(T0.AddMinutes(3))!.Title);
        Assert.Equal("Standup", store.At(T0.AddMinutes(-4))!.Title);   // joined a bit early
        Assert.Null(store.At(T0.AddMinutes(60)));
        Assert.Equal(["Meera"], store.At(T0)!.Attendees);
        Assert.Equal("Review", Assert.Single(store.Upcoming(T0.AddMinutes(100), TimeSpan.FromMinutes(30))).Title);

        store.Replace(T0.AddDays(-1), T0.AddDays(7), [review]);       // standup removed in the next sync
        Assert.Null(store.At(T0.AddMinutes(3)));
    }

    // ------------------------------------------------------------------ task sync

    private sealed class FakeHttp(Func<HttpRequestMessage, string, (HttpStatusCode, string)> reply) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Auth, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add((request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
            var (status, text) = reply(request, body);
            return new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        }
    }

    private static Todo SampleTodo(TodoStatus status = TodoStatus.Open, string? externalId = null) =>
        new(7, Day0, "Fix lead import duplicate check", "Compare emails in lower case.", TodoKind.BugFix, "P0-1", "me",
            new DateOnly(2026, 11, 12), "CRM", status, Evidence: "same email se do lead ban rahe hain", ExternalId: externalId);

    [Fact]
    public async Task GitHub_creates_an_issue_with_the_quote_and_closes_it()
    {
        var fake = new FakeHttp((_, _) => (HttpStatusCode.Created, """{"number":42}"""));
        using var http = new HttpClient(fake);
        var github = TaskTrackers.Create(new TaskSyncSettings { Target = TaskTarget.GitHub, GitHubRepo = "acme/crm" }, "ghp_test", http)!;

        var id = await github.PushAsync(SampleTodo(), CancellationToken.None);
        await github.UpdateStatusAsync(SampleTodo(TodoStatus.Done, id), CancellationToken.None);

        Assert.Equal("github:42", id);
        var (method, url, auth, body) = fake.Requests[0];
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("https://api.github.com/repos/acme/crm/issues", url);
        Assert.Equal("Bearer ghp_test", auth);
        Assert.Contains("Fix lead import duplicate check", body, StringComparison.Ordinal);
        Assert.Contains("same email se do lead ban rahe hain", body, StringComparison.Ordinal);
        Assert.Contains("due 2026-11-12", body, StringComparison.Ordinal);
        Assert.Equal(HttpMethod.Patch, fake.Requests[1].Method);
        Assert.EndsWith("/issues/42", fake.Requests[1].Url, StringComparison.Ordinal);
        Assert.Contains("\"state\":\"closed\"", fake.Requests[1].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Jira_moves_the_issue_through_its_done_transition()
    {
        var fake = new FakeHttp((r, _) => r.Method == HttpMethod.Get
            ? (HttpStatusCode.OK, """{"transitions":[{"id":"11","name":"In Progress","to":{"statusCategory":{"key":"indeterminate"}}},{"id":"31","name":"Done","to":{"statusCategory":{"key":"done"}}}]}""")
            : (HttpStatusCode.NoContent, ""));
        using var http = new HttpClient(fake);
        var jira = TaskTrackers.Create(new TaskSyncSettings
        {
            Target = TaskTarget.Jira, JiraSite = "https://acme.atlassian.net", JiraProject = "CRM", JiraEmail = "abby@example.com",
        }, "token", http)!;

        await jira.UpdateStatusAsync(SampleTodo(TodoStatus.Done, "jira:CRM-12"), CancellationToken.None);

        Assert.Equal("https://acme.atlassian.net/rest/api/3/issue/CRM-12/transitions", fake.Requests[0].Url);
        Assert.StartsWith("Basic ", fake.Requests[0].Auth, StringComparison.Ordinal);
        Assert.Contains("\"id\":\"31\"", fake.Requests[1].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tracker_errors_surface_with_the_status_code()
    {
        using var http = new HttpClient(new FakeHttp((_, _) => (HttpStatusCode.Unauthorized, """{"message":"Bad credentials"}""")));
        var github = TaskTrackers.Create(new TaskSyncSettings { Target = TaskTarget.GitHub, GitHubRepo = "acme/crm" }, "bad", http)!;
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => github.PushAsync(SampleTodo(), CancellationToken.None));
        Assert.Contains("401", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void No_tracker_without_a_token_or_a_place()
    {
        using var http = new HttpClient(new FakeHttp((_, _) => (HttpStatusCode.OK, "{}")));
        Assert.Null(TaskTrackers.Create(new TaskSyncSettings { Target = TaskTarget.GitHub, GitHubRepo = "acme/crm" }, "", http));
        Assert.Null(TaskTrackers.Create(new TaskSyncSettings { Target = TaskTarget.GitHub, GitHubRepo = "no-slash" }, "t", http));
        Assert.Null(TaskTrackers.Create(new TaskSyncSettings { Target = TaskTarget.None }, "t", http));
        Assert.Equal("Azure DevOps CRM", TaskTrackers.Create(new TaskSyncSettings
        {
            Target = TaskTarget.AzureDevOps, AdoOrganization = "acme", AdoProject = "CRM",
        }, "t", http)!.Name);
    }

    [Fact]
    public void Synced_todo_keeps_its_external_id()
    {
        var todo = AddTodo("Send to GitHub");
        _notes.SetExternalId(todo.Id, "github:42", "GitHub acme/crm");
        Assert.Equal("github:42", _notes.GetTodo(todo.Id)!.ExternalId);
    }

    // ------------------------------------------------------------------ settings

    [Fact]
    public void New_settings_sections_survive_a_save_and_load()
    {
        var path = Path.Combine(_dir, "settings.json");
        var saved = new SvaraSaarSettings
        {
            Calendar = new CalendarSettings { BriefMinutesBefore = 5 },
            Tasks = new TaskSyncSettings { Target = TaskTarget.Jira, JiraSite = "https://acme.atlassian.net", JiraProject = "CRM", JiraEmail = "a@b.c" },
            Privacy = new PrivacySettings { RedactTranscripts = false, KeepTranscriptDays = 30, KeepNotesDays = 365, KeepFinishedTodosDays = 60 },
            Appearance = new AppearanceSettings { Look = LookStyle.Standard, BarX = 100, BarY = 20, LiveCaptions = false, WelcomeDone = true },
            Notes = new NotesSettings { Template = "standup" },
            Capture = new CaptureSettings { BuiltInEchoCancellation = false },
        };
        SettingsFile.Save(path, saved);
        var loaded = SettingsFile.Load(path);

        Assert.Equal(saved.Calendar, loaded.Calendar);
        Assert.Equal(saved.Tasks, loaded.Tasks);
        Assert.Equal(saved.Privacy, loaded.Privacy);
        Assert.Equal(saved.Appearance, loaded.Appearance);
        Assert.Equal("standup", loaded.Notes.Template);
        Assert.False(loaded.Capture.BuiltInEchoCancellation);
    }
}
