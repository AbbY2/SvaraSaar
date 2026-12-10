using Microsoft.Data.Sqlite;
using SvaraSaar.Ai;
using SvaraSaar.Audio;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;
using SvaraSaar.Core.Speakers;
using SvaraSaar.Data;
using SvaraSaar.Pipeline;
using SvaraSaar.Speech;

namespace SvaraSaar.Tests;

/// <summary>Fake fingerprints: the clip's sample value picks one of a few fixed voices.</summary>
internal sealed class ToneEmbedder : ISpeakerEmbedder
{
    public float[]? Embed(ReadOnlySpan<float> audio16kMono)
    {
        if (audio16kMono.Length < 16000 * 1.2)
        {
            return null;
        }

        var level = audio16kMono[audio16kMono.Length / 2];
        var v = new float[8];
        v[level > 0.25f ? 0 : 1] = 1;     // 0.3 = voice A, 0.1 = voice B
        v[7] = 0.1f;
        return SpeakerMatcher.Normalize(v);
    }
}

public sealed class SpeakerTests : IDisposable
{
    private static readonly SpeakerSettings Settings = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _db;
    private readonly SpeakerStore _speakers;

    public SpeakerTests()
    {
        Directory.CreateDirectory(_dir);
        _db = SvaraSaarDatabase.Open(Path.Combine(_dir, "s.db"), "k");
        _speakers = new SpeakerStore(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static float[] Unit(params float[] v) => SpeakerMatcher.Normalize(v);

    [Fact]
    public void Matcher_follows_measured_rules()
    {
        VoiceProfile[] known = [new(1, Unit(1, 0, 0), 5), new(2, Unit(0, 1, 0), 5)];
        Assert.Equal(new MatchDecision(1, 1.0, false, true), SpeakerMatcher.Decide(known, Unit(1, 0, 0), 2, null, Settings));
        Assert.True(SpeakerMatcher.Decide(known, Unit(0, 0, 1), 3, null, Settings).CreateNew);        // clear new voice
        var shortUnclear = SpeakerMatcher.Decide(known, Unit(0, 0, 1), 1.5, 2, Settings);
        Assert.Equal((2L, false), (shortUnclear.SpeakerId!.Value, shortUnclear.CreateNew));           // too short: stays with previous
        var near = SpeakerMatcher.Decide(known, Unit(0.6f, 0.8f, 0), 2, 1, Settings);                 // 0.6 + stay bonus beats 0.8? no: 0.68 < 0.8
        Assert.Equal(2L, near.SpeakerId);
        var sticky = SpeakerMatcher.Decide(known, Unit(0.75f, 0.66f, 0), 2, 1, Settings);              // 0.75 + 0.08 > 0.66
        Assert.Equal(1L, sticky.SpeakerId);
    }

    [Fact]
    public void New_voices_get_placeholders_and_are_recognised_again()
    {
        var (a, _) = _speakers.Identify([1, 0, 0, 0], 3, null, Settings);
        var (b, _) = _speakers.Identify([0, 1, 0, 0], 3, a, Settings);
        var (again, score) = _speakers.Identify([0.95f, 0.05f, 0, 0], 2, b, Settings);
        Assert.Equal(["Voice 1", "Voice 2"], _speakers.People().Select(p => p.Name).Order());
        Assert.Equal(a, again);
        Assert.True(score > 0.9);
    }

    [Fact]
    public void Renaming_a_placeholder_updates_notes_but_never_a_real_name_mentioned_elsewhere()
    {
        var conversations = new ConversationStore(_db, new ConversationSettings());
        var notes = new NotesStore(_db);
        var voice1 = _speakers.Create(Unit(1, 0), 3);
        var voice12 = Enumerable.Range(0, 11).Select(_ => _speakers.Create(Unit(0, 1), 3)).ToList()[^1];   // "Voice 12"
        var t0 = DateTimeOffset.UtcNow.AddHours(-2);
        var conv = conversations.AddSegment(new NewSegment(t0, t0.AddSeconds(5), AudioSourceKind.Call, "Rahul se poochna", SpeakerId: voice1)).ConversationId;
        notes.AddTodo(new Todo(0, DateOnly.FromDateTime(DateTime.Now), "Voice 1: ask Rahul about Voice 12", "", TodoKind.FollowUp, "none", "Voice 1",
            null, "Other", TodoStatus.Open, ConversationId: conv));

        _speakers.Rename(voice1, "Meera");

        var todo = Assert.Single(notes.ListTodos());
        Assert.Equal("Meera: ask Rahul about Voice 12", todo.Title);   // "Voice 12" and the real "Rahul" untouched
        Assert.Equal("Meera", todo.Owner);
        Assert.Contains("Meera (call)", conversations.Transcript(conv), StringComparison.Ordinal);
        _speakers.Rename(voice1, "Meera Sharma");                       // a real name is not rewritten in text
        Assert.Equal("Meera: ask Rahul about Voice 12", notes.ListTodos()[0].Title);
        Assert.Contains("Meera Sharma (call)", conversations.Transcript(conv), StringComparison.Ordinal);
        Assert.Equal("Voice 12", _speakers.Get(voice12)!.Name);
    }

    [Fact]
    public void Merge_moves_lines_and_hides_the_duplicate()
    {
        var conversations = new ConversationStore(_db, new ConversationSettings());
        var a = _speakers.Create(Unit(1, 0), 3, "Meera", SpeakerKind.Named);
        var b = _speakers.Create(Unit(0.9f, 0.1f), 3);
        var t0 = DateTimeOffset.UtcNow.AddHours(-1);
        var conv = conversations.AddSegment(new NewSegment(t0, t0.AddSeconds(3), AudioSourceKind.Call, "haan theek hai", SpeakerId: b)).ConversationId;

        _speakers.Merge(b, a);

        Assert.Equal(["Meera"], _speakers.People().Select(p => p.Name));
        Assert.Contains("Meera (call)", conversations.Transcript(conv), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => _speakers.Merge(a, a));
    }

    [Fact]
    public void Naming_a_voice_from_a_line_renames_it_or_joins_the_person_who_has_the_name()
    {
        var conversations = new ConversationStore(_db, new ConversationSettings());
        var notes = new NotesStore(_db);
        var priya = _speakers.Create(Unit(1, 0), 3, "Priya", SpeakerKind.Named);
        var voice2 = _speakers.Create(Unit(0, 1), 3);
        var voice3 = _speakers.Create(Unit(0.7f, 0.7f), 3);
        var t0 = DateTimeOffset.UtcNow.AddHours(-1);
        var conv = conversations.AddSegment(new NewSegment(t0, t0.AddSeconds(3), AudioSourceKind.Call, "Release notes share kar dena", SpeakerId: voice3)).ConversationId;
        conversations.AddSegment(new NewSegment(t0.AddSeconds(5), t0.AddSeconds(8), AudioSourceKind.Call, "Haan, main bhej dungi", SpeakerId: voice2));
        var placeholder = _speakers.Get(voice3)!.Name;                                // "Voice N"
        Assert.StartsWith("Voice ", placeholder, StringComparison.Ordinal);
        notes.AddTodo(new Todo(0, DateOnly.FromDateTime(DateTime.Now), "Send the release notes", "", TodoKind.FollowUp, "none", placeholder,
            null, "Other", TodoStatus.Open, ConversationId: conv));

        var line = conversations.Lines(conv).First(l => l.Text.StartsWith("Release", StringComparison.Ordinal));
        Assert.Equal(voice3, line.SpeakerId);                                         // lines carry their voice

        var (named, merged) = _speakers.NameVoice(voice2, "Ravi", "Abby");          // a new name: renamed
        Assert.False(merged);
        Assert.Equal(("Ravi", SpeakerKind.Named), (named.Name, named.Kind));

        Assert.Equal(priya, _speakers.SameName(voice3, " priya ")!.Id);              // the form warns before joining
        var (joined, wasMerged) = _speakers.NameVoice(voice3, "priya", "Abby");      // someone has the name: one Priya
        Assert.True(wasMerged);
        Assert.Equal(priya, joined.Id);
        Assert.Equal(["Priya", "Ravi"], _speakers.People(0).Select(p => p.Name).Order());
        Assert.Equal(priya, conversations.Lines(conv).First(l => l.Text.StartsWith("Release", StringComparison.Ordinal)).SpeakerId);
        Assert.Equal("Priya", Assert.Single(notes.ListTodos()).Owner);               // the placeholder in the to-do follows

        Assert.Equal(SpeakerKind.Me, _speakers.NameVoice(voice2, "abby", "Abby").Speaker.Kind);   // your own name marks you
    }

    [Fact]
    public void Dominant_mic_voice_becomes_me()
    {
        var conversations = new ConversationStore(_db, new ConversationSettings());
        var mine = _speakers.Create(Unit(1, 0), 3);
        var other = _speakers.Create(Unit(0, 1), 3);
        var t = DateTimeOffset.UtcNow.AddHours(-3);
        for (var i = 0; i < 10; i++)
        {
            conversations.AddSegment(new NewSegment(t, t.AddSeconds(15), AudioSourceKind.Me, "main kar dunga", SpeakerId: mine));
            t = t.AddSeconds(20);
        }

        conversations.AddSegment(new NewSegment(t, t.AddSeconds(10), AudioSourceKind.Me, "haan", SpeakerId: other));
        Assert.Null(_speakers.MaybeEnrollMe("Abby", minMicSeconds: 500));   // not enough mic speech yet
        Assert.Equal(mine, _speakers.MaybeEnrollMe("Abby"));
        Assert.Equal((SpeakerKind.Me, "Abby"), (_speakers.Get(mine)!.Kind, _speakers.Get(mine)!.Name));
        Assert.Null(_speakers.MaybeEnrollMe("Abby"));                        // only once
    }

    [Fact]
    public async Task Worker_splits_a_clip_into_runs_per_voice()
    {
        var conversations = new ConversationStore(_db, new ConversationSettings());
        var spool = new ClipSpool(Path.Combine(_dir, "q"));
        var t0 = new DateTimeOffset(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);
        // One 6 s clip: 3 s of voice A (0.3) then 3 s of voice B (0.1).
        var audio = Enumerable.Repeat(0.3f, 48000).Concat(Enumerable.Repeat(0.1f, 48000)).ToArray();
        spool.Enqueue(new Utterance(AudioSourceKind.Call, t0, t0.AddSeconds(6), audio));
        var engine = new FakeEngine("fake", false, () => new TranscriptionResult(
        [
            new TranscribedSegment(0.0, 1.4, "lead import mein duplicate", -0.2, 0.01),
            new TranscribedSegment(1.5, 2.9, "check nahi ho raha", -0.2, 0.01),
            new TranscribedSegment(3.1, 5.8, "main fix kar dunga", -0.2, 0.01),
        ], "hi", "fake"));
        using var worker = new TranscriptionWorker(spool, new SpeechRouter(engine, null, new SpeechSettings()), conversations,
            speakers: new SpeakerTracking(new ToneEmbedder(), _speakers, Settings));

        var saved = await worker.ProcessNextGroupAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(saved);
        Assert.Equal(["lead import mein duplicate check nahi ho raha", "main fix kar dunga"], saved.Select(s => s.Text));
        Assert.NotEqual(saved[0].SpeakerId, saved[1].SpeakerId);
        Assert.All(saved, s => Assert.NotNull(s.SpeakerId));
        Assert.Equal(t0.AddSeconds(3.1), saved[1].StartedAt);
        Assert.Equal(2, _speakers.People().Count);
    }
}
