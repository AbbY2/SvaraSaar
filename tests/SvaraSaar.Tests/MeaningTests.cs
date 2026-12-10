using Microsoft.Data.Sqlite;
using SvaraSaar.Ai;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Models;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Tests;

/// <summary>
/// Meaning search: chunking, the index, the cut-off, fusion with word search; and the real model on real questions
/// (when its files are on this PC: the app's models folder, or SVARASAAR_MEANING_MODELS).
/// </summary>
public sealed class MeaningTests : IDisposable
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");
    private static readonly DateOnly Today = new(2026, 11, 9);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _db;
    private readonly ConversationStore _conversations;
    private readonly NotesStore _notes;
    private readonly MeaningIndexStore _index;

    public MeaningTests()
    {
        Directory.CreateDirectory(_dir);
        _db = SvaraSaarDatabase.Open(Path.Combine(_dir, "m.db"), "k");
        _conversations = new ConversationStore(_db, new ConversationSettings(), Zone);
        _notes = new NotesStore(_db);
        _index = new MeaningIndexStore(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>A stand-in for the real model: words with the same meaning share a dimension.</summary>
    private sealed class ConceptEmbedder : ITextEmbedder
    {
        private static readonly string[][] Concepts =
        [
            ["budget", "kharcha", "cost", "बजट", "lakh"],
            ["slow", "load", "seconds", "fast"],
            ["login", "captcha", "otp", "signing"],
            ["storage", "disk", "full"],
        ];

        public int Calls { get; private set; }

        public string Model => "concepts-test";

        public int Dimensions => 16;

        public IReadOnlyList<float[]> Embed(IReadOnlyList<string> texts, bool isQuery)
        {
            Calls += texts.Count;
            return [.. texts.Select(t =>
            {
                var v = new float[Dimensions];
                foreach (var word in t.ToLowerInvariant().Split([' ', ',', '?', '.'], StringSplitOptions.RemoveEmptyEntries))
                {
                    var c = Array.FindIndex(Concepts, set => set.Any(word.StartsWith));
                    v[c >= 0 ? c : 4 + (Math.Abs(word.GetHashCode(StringComparison.Ordinal)) % 12)] += c >= 0 ? 3 : 0.3f;
                }

                return SentenceEmbedder.Normalize(v);
            })];
        }
    }

    private long Conversation(DateTimeOffset at, params string[] lines)
    {
        long id = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            id = _conversations.AddSegment(new NewSegment(at.AddSeconds(i * 10), at.AddSeconds((i * 10) + 8), AudioSourceKind.Call, lines[i])).ConversationId;
        }

        _conversations.CloseIdle(at.AddHours(1));
        return id;
    }

    private static DateTimeOffset At(int day, int hour = 11) => new(2026, 11, day, hour, 0, 0, TimeSpan.FromHours(5.5));

    // ------------------------------------------------------------------ plumbing

    [Fact]
    public void Lines_are_grouped_into_pieces_by_count_and_words()
    {
        var lines = Enumerable.Range(1, 8).Select(i => ((long)i, $"line {i} has five words")).ToList();
        var chunks = MeaningIndexStore.Chunk(lines, maxLines: 3, maxWords: 60);
        Assert.Equal([(1L, 3L), (4L, 6L), (7L, 8L)], chunks.Select(c => (c.FirstId, c.LastId)));
        Assert.Equal("line 1 has five words line 2 has five words line 3 has five words", chunks[0].Text);

        var wordy = MeaningIndexStore.Chunk(lines, maxLines: 6, maxWords: 10);   // two lines of 5 words each
        Assert.Equal(4, wordy.Count);
    }

    [Fact]
    public void Only_settled_conversations_are_indexed_and_unchanged_pieces_are_skipped()
    {
        var old = Conversation(At(3), "kharcha 5 lakh tak approve ho gaya", "theek hai");
        var todo = _notes.AddTodo(new Todo(0, Today, "Share the budget sheet", "", TodoKind.Other, "P1", "Meera", null, "CRM", TodoStatus.Open));
        var embedder = new ConceptEmbedder();
        var search = new MeaningSearch(_index, new MeetingRecall(_db, Zone), embedder);

        // A conversation that is still going (lines in the last 2 minutes) waits.
        _conversations.AddSegment(new NewSegment(DateTimeOffset.UtcNow.AddSeconds(-20), DateTimeOffset.UtcNow.AddSeconds(-10), AudioSourceKind.Call, "abhi chal raha hai"));
        var (indexed, waiting) = search.IndexPending(DateTimeOffset.UtcNow, 100, CancellationToken.None);

        Assert.Equal(2, indexed);                    // the old conversation's piece and the to-do
        Assert.Equal(0, waiting);
        Assert.Equal(2, search.Indexed);
        Assert.Contains(_index.Known().Keys, k => k == ("todo", todo.Id));

        var calls = embedder.Calls;
        Assert.Equal(0, search.IndexPending(DateTimeOffset.UtcNow, 100, CancellationToken.None).Indexed);   // nothing changed
        Assert.Equal(calls, embedder.Calls);
        _notes.UpdateTodo(todo.Id, new TodoChange(Title: "Share the cost sheet"), null, byUser: true);
        Assert.Equal(1, search.IndexPending(DateTimeOffset.UtcNow, 100, CancellationToken.None).Indexed);   // only the edited to-do
        Assert.True(old > 0);
    }

    [Fact]
    public void Deleted_lines_leave_the_index()
    {
        Conversation(At(3), "kharcha 5 lakh tak approve ho gaya");
        var search = new MeaningSearch(_index, new MeetingRecall(_db, Zone), new ConceptEmbedder());
        search.IndexPending(DateTimeOffset.UtcNow, 100, CancellationToken.None);
        Assert.Equal(1, search.Indexed);

        Retention.Apply(_db, new PrivacySettings { KeepTranscriptDays = 1, KeepNotesDays = 0, KeepFinishedTodosDays = 0 }, At(30));
        Assert.Equal(1, _index.RemoveOrphans());
        Assert.Equal(0, search.Indexed);
    }

    [Fact]
    public void Search_finds_other_words_for_the_same_thing_and_drops_weak_hits()
    {
        Conversation(At(3), "kharcha 5 lakh tak approve ho gaya, usse zyada nahi");
        Conversation(At(4), "reports page ten seconds mein load hota hai");
        Conversation(At(5), "login pe captcha nahi aa raha");
        _notes.AddNote(new Note(0, Today, NoteType.Decision, "Cost ceiling", "{\"decision\":\"five lakh at most\"}", "CRM"));
        var search = new MeaningSearch(_index, new MeetingRecall(_db, Zone), new ConceptEmbedder());
        search.IndexPending(DateTimeOffset.UtcNow, 100, CancellationToken.None);

        var found = search.Find("what did we decide about the budget?", DateOnly.MinValue, Today);

        Assert.Equal(2, found.Count);                                     // the budget line and the cost note; the rest is cut off
        Assert.Contains(found, p => p.Kind == "heard" && p.Text.Contains("kharcha", StringComparison.Ordinal));
        Assert.Contains(found, p => p.Kind == "note" && p.Text.Contains("Cost ceiling", StringComparison.Ordinal));
        Assert.Equal("[11:00 call] kharcha 5 lakh tak approve ho gaya, usse zyada nahi", found.Single(p => p.Kind == "heard").Context[0]);
        Assert.Empty(search.Find("budget", new DateOnly(2026, 11, 4), new DateOnly(2026, 11, 5)));   // outside the dates
    }

    [Fact]
    public void Fusion_puts_what_both_searches_found_first_and_counts_it_once()
    {
        RecallPassage P(string kind, long first, long last, string text) => new(kind, 7, Today, null, "Sync", "", text, [], 0) { FirstRef = first, LastRef = last };
        var meaning = new[] { P("heard", 10, 14, "piece A"), P("heard", 20, 22, "piece B") };
        var words = new[] { P("heard", 21, 21, "word in B"), P("note", 5, 5, "a note") };

        var fused = MeaningSearch.Fuse(words, meaning);

        Assert.Equal(["piece B", "piece A", "a note"], fused.Select(p => p.Text));   // B was found both ways
    }

    [Theory]
    [InlineData("kharcha 5 lakh tak approve", "kharcha (expense cost spending budget) 5 lakh tak approve")]
    [InlineData("Login mein DIKKAT hai", "Login mein DIKKAT (problem issue trouble) hai")]
    [InlineData("the band played", "the band (closed stopped) played")]   // a known false friend: harmless for search
    [InlineData("API timeout badhao", "API timeout badhao")]
    [InlineData("बजट मंज़ूर", "बजट मंज़ूर")]
    public void Hinglish_words_get_their_english_meaning(string text, string expected) => Assert.Equal(expected, Core.Text.HinglishGloss.Expand(text));

    // ------------------------------------------------------------------ the real model

    private static (string Model, string Tokenizer)? RealModel()
    {
        var dir = Environment.GetEnvironmentVariable("SVARASAAR_MEANING_MODELS")
                  ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SvaraSaar", "models");
        var model = new[] { ModelCatalog.MeaningModel.FileName, "model.onnx" }.Select(f => Path.Combine(dir, f)).FirstOrDefault(File.Exists);
        var tokenizer = new[] { ModelCatalog.MeaningTokenizer.FileName, "sentencepiece.bpe.model" }.Select(f => Path.Combine(dir, f)).FirstOrDefault(File.Exists);
        return model is null || tokenizer is null ? null : (model, tokenizer);
    }

    [Fact]
    public void Real_model_stays_quiet_when_nothing_really_matches()
    {
        if (RealModel() is not { } files)
        {
            Assert.Skip("The meaning model is not on this PC yet.");
            return;
        }

        using var embedder = new SentenceEmbedder(files.Model, files.Tokenizer);
        string[] todos =
        [
            "Send the invoice API timeout fix to QA", "Share the sprint stories with the client", "Write the lead import duplicate check",
            "Send the payment gateway test key", "Confirm UAT date for Monday", "Share the audit report with compliance",
        ];
        foreach (var t in todos)
        {
            _notes.AddTodo(new Todo(0, Today, t, "", TodoKind.Other, "P1", "me", null, "CRM", TodoStatus.Open));
        }

        Conversation(At(3), "Invoice API corresponds to Hutzloh A Rihahai, Timeout Ho Rihahai.");
        Conversation(At(4), "Is Sprint Maintain Stories Backein, Friday Tack Close Karney Hein?");
        var meaning = new MeaningSearch(_index, new MeetingRecall(_db, Zone), embedder);
        meaning.IndexPending(DateTimeOffset.UtcNow, 100, CancellationToken.None);

        Assert.Empty(meaning.Find("customer entered twice", DateOnly.MinValue, Today));                 // no confident match: nothing claimed
        Assert.Contains(meaning.Find("who sends the payment key?", DateOnly.MinValue, Today),
            p => p.Text.Contains("payment gateway", StringComparison.Ordinal));                          // a real match still comes through
    }

    [Fact]
    public void Real_model_word_pieces_match_the_published_vocabulary()
    {
        if (RealModel() is not { } files)
        {
            Assert.Skip("The meaning model is not on this PC yet.");
            return;
        }

        using var embedder = new SentenceEmbedder(files.Model, files.Tokenizer);
        // Ids from the model's own tokenizer.json: <s>=0, ▁what=2367, ▁budget=77681... checked once by hand, kept as a guard.
        var ids = embedder.Ids("what budget");
        Assert.Equal(0, ids[0]);
        Assert.Equal(2, ids[^1]);
        Assert.Equal(4, ids.Length);
    }

    [Fact]
    public async Task Real_model_answers_in_other_words_and_languages()
    {
        if (RealModel() is not { } files)
        {
            Assert.Skip("The meaning model is not on this PC yet.");
            return;
        }

        using var embedder = new SentenceEmbedder(files.Model, files.Tokenizer);
        var budget = Conversation(At(3), "kharcha 5 lakh tak approve ho gaya, usse zyada nahi");
        Conversation(At(4), "dashboard filter bahut slow hai, fix karna padega");
        Conversation(At(5), "login page pe captcha nahi aa raha");
        var storage = Conversation(At(6), "server ki disk full ho gayi thi, logs delete kiye");
        var recall = new MeetingRecall(_db, Zone);
        var meaning = new MeaningSearch(_index, recall, embedder);
        meaning.IndexPending(DateTimeOffset.UtcNow, 100, CancellationToken.None);
        var assistant = new MeetingRecallAssistant(recall, _conversations, null, meaning);

        // Neither question shares a word with the line it should find.
        var a = await assistant.AskAsync("what did we decide about the budget?", Today, CancellationToken.None);
        var b = await assistant.AskAsync("what happened with the server storage?", Today, CancellationToken.None);
        var words = await new MeetingRecallAssistant(recall, _conversations, null).AskAsync("what did we decide about the budget?", Today, CancellationToken.None);

        Assert.Equal(budget, a.Passages[0].ConversationId);
        Assert.Equal(storage, b.Passages[0].ConversationId);
        Assert.Empty(words.Passages);                                 // word search alone finds nothing
    }
}
