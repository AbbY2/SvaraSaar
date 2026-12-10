using Microsoft.Data.Sqlite;
using SvaraSaar.Ai;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Tests;

/// <summary>Ask across all meetings (v2): reading the question, finding the moments, the cited answer.</summary>
public sealed class AskAllTests : IDisposable
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");
    private static readonly DateOnly Today = new(2026, 11, 9);   // a Monday

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _db;
    private readonly ConversationStore _conversations;
    private readonly NotesStore _notes;

    public AskAllTests()
    {
        Directory.CreateDirectory(_dir);
        _db = SvaraSaarDatabase.Open(Path.Combine(_dir, "ask.db"), "k");
        _conversations = new ConversationStore(_db, new ConversationSettings(), Zone);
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

    private static DateTimeOffset At(int month, int day, int hour = 11) => new(2026, month, day, hour, 0, 0, TimeSpan.FromHours(5.5));

    // ------------------------------------------------------------------ reading the question

    [Fact]
    public void Reads_people_dates_and_search_words()
    {
        var scope = QuestionReader.Read("What did Ravi decide about the invoice API last month?", Today, ["Ravi Kumar", "Meera"]);

        Assert.Equal(["Ravi"], scope.People);
        Assert.Equal(new DateOnly(2026, 10, 1), scope.From);
        Assert.Equal(new DateOnly(2026, 10, 31), scope.To);
        Assert.Equal("October 2026", scope.When);
        Assert.Contains("invoice", scope.Terms);
        Assert.Contains("api", scope.Terms);
        Assert.Contains("decide", scope.Terms);
        Assert.DoesNotContain("what", scope.Terms);
        Assert.DoesNotContain("last", scope.Terms);
    }

    [Fact]
    public void Reads_hinglish_time_phrases_and_drops_fillers()
    {
        var scope = QuestionReader.Read("Pichle hafte client ne payment gateway ke baare mein kya bola?", Today);

        Assert.Equal(new DateOnly(2026, 11, 2), scope.From);
        Assert.Equal(new DateOnly(2026, 11, 8), scope.To);
        Assert.Equal(["client", "payment", "gateway"], scope.Terms);
    }

    [Theory]
    [InlineData("What may break in the release?", "any time")]
    [InlineData("Decisions in May about pricing", "May 2026")]
    [InlineData("bugs in the last 10 days", "the last 10 days")]
    [InlineData("kal standup mein kya hua", "yesterday")]
    [InlineData("this week deploy", "this week")]
    public void Reads_time_ranges(string question, string expected) => Assert.Equal(expected, QuestionReader.Read(question, Today).When);

    [Fact]
    public void Trims_english_endings_so_prefix_search_finds_related_words()
    {
        var scope = QuestionReader.Read("who decided timeouts for payments", Today);
        Assert.Contains("decid", scope.Terms);
        Assert.Contains("timeout", scope.Terms);
        Assert.Contains("payment", scope.Terms);
    }

    // ------------------------------------------------------------------ finding the moments

    [Fact]
    public void Recall_finds_ranked_moments_with_context_inside_the_dates()
    {
        Conversation(At(10, 14), "invoice API timeout ho raha hai prod pe", "gateway ka timeout 60 second kar dete hain", "theek hai, Friday tak");
        Conversation(At(11, 3), "invoice API ab theek chal raha hai", "good, close the ticket");
        Conversation(At(10, 20), "dashboard filter slow hai");

        var all = new MeetingRecall(_db, Zone).Find(["invoice", "timeout"], DateOnly.MinValue, Today);
        var october = new MeetingRecall(_db, Zone).Find(["invoice", "timeout"], new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31));

        Assert.Equal(2, all.Select(p => p.ConversationId).Distinct().Count());
        Assert.All(october, p => Assert.Equal(10, p.Day.Month));
        Assert.Contains("invoice API timeout ho raha hai prod pe", october[0].Text, StringComparison.Ordinal);   // both words: ranked first
        Assert.Contains(october[0].Context, l => l.Contains("60 second", StringComparison.Ordinal));
        Assert.DoesNotContain(all, p => p.Text.Contains("dashboard", StringComparison.Ordinal));
    }

    [Fact]
    public void Recall_includes_notes_and_todos()
    {
        var conv = Conversation(At(11, 5), "release notes bana do");
        _notes.AddTodo(new Todo(0, new DateOnly(2026, 11, 5), "Write release notes", "For v2.3", TodoKind.Other, "P1", "Meera", null, "CRM",
            TodoStatus.Open, ConversationId: conv));

        var found = new MeetingRecall(_db, Zone).Find(["release"], DateOnly.MinValue, Today);

        Assert.Contains(found, p => p.Kind == "todo" && p.Text.Contains("owner: Meera", StringComparison.Ordinal));
        Assert.Contains(found, p => p.Kind == "heard");
    }

    // ------------------------------------------------------------------ the answer

    [Fact]
    public async Task Answer_cites_meetings_and_flags_quotes_that_are_not_there()
    {
        var oct = Conversation(At(10, 14), "invoice API timeout ho raha hai prod pe", "gateway ka timeout 60 second kar dete hain");
        var model = new FakeNoteModel(_ => $$"""
            {"answer":"On 14 Oct the team chose a 60 second gateway timeout.",
             "sources":[{"meeting_id":{{oct}},"quote":"gateway ka timeout 60 second kar dete hain"},
                        {"meeting_id":{{oct}},"quote":"Ravi approved the budget"},
                        {"meeting_id":99999,"quote":"anything"}]}
            """);

        var answer = await new MeetingRecallAssistant(new MeetingRecall(_db, Zone), _conversations, model)
            .AskAsync("What was decided about the invoice timeout?", Today, CancellationToken.None);

        Assert.True(answer.UsedModel);
        Assert.Equal("On 14 Oct the team chose a 60 second gateway timeout.", answer.Answer);
        Assert.True(answer.Sources[0].Found);
        Assert.Equal(new DateOnly(2026, 10, 14), answer.Sources[0].Day);
        Assert.False(answer.Sources[1].Found);
        Assert.False(answer.Sources[2].Found);
        Assert.Contains($"<meeting id=\"{oct}\" day=\"2026-10-14\"", model.Inputs[0], StringComparison.Ordinal);
        Assert.Contains("<question>What was decided about the invoice timeout?</question>", model.Inputs[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_model_the_moments_are_the_answer()
    {
        Conversation(At(10, 14), "invoice API timeout ho raha hai prod pe");
        var answer = await new MeetingRecallAssistant(new MeetingRecall(_db, Zone), _conversations, null)
            .AskAsync("invoice timeout", Today, CancellationToken.None);

        Assert.False(answer.UsedModel);
        Assert.Single(answer.Passages);
        Assert.StartsWith("1 matching moment", answer.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_matching_never_calls_the_model()
    {
        Conversation(At(10, 14), "invoice API timeout ho raha hai prod pe");
        var model = new FakeNoteModel(_ => throw new InvalidOperationException("should not be called"));
        var assistant = new MeetingRecallAssistant(new MeetingRecall(_db, Zone), _conversations, model);

        var none = await assistant.AskAsync("What about the dashboard filter?", Today, CancellationToken.None);
        var vague = await assistant.AskAsync("what did they say?", Today, CancellationToken.None);

        Assert.StartsWith("Nothing in your meetings", none.Answer, StringComparison.Ordinal);
        Assert.StartsWith("Add a few words", vague.Answer, StringComparison.Ordinal);
        Assert.Empty(model.Inputs);
    }
}
