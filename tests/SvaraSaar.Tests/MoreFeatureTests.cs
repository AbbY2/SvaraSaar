using Microsoft.Data.Sqlite;
using NAudio.Wave;
using SvaraSaar.Ai;
using SvaraSaar.Audio;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;
using SvaraSaar.Core.Settings;
using SvaraSaar.Core.Text;
using SvaraSaar.Data;
using SvaraSaar.Pipeline;

namespace SvaraSaar.Tests;

/// <summary>Usage meter, line hints, shortcuts, recording import, translation and the commitments tracker.</summary>
public sealed class MoreFeatureTests : IDisposable
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");
    private static readonly DateOnly Monday = new(2026, 11, 9);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection _db;
    private readonly ConversationStore _conversations;
    private readonly NotesStore _notes;

    public MoreFeatureTests()
    {
        Directory.CreateDirectory(_dir);
        _db = SvaraSaarDatabase.Open(Path.Combine(_dir, "more.db"), "k");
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

    private Todo Todo(string title, string owner, DateOnly day, DateOnly? due = null, long? conversationId = null) =>
        _notes.AddTodo(new Todo(0, day, title, "", TodoKind.Other, "P1", owner, due, "CRM", TodoStatus.Open, Evidence: "kal tak bhej dunga", ConversationId: conversationId));

    // ------------------------------------------------------------------ line hints

    [Theory]
    [InlineData("Meera, P0 hai, kal tak fix karna hai", "P0", "2026-11-10", null)]
    [InlineData("prod down hai, jaldi dekho", "P0", null, null)]
    [InlineData("jaldi bhejo please", "P1", null, null)]
    [InlineData("I'll send the deck by Friday", null, "2026-11-13", "me")]
    [InlineData("Ravi deploy karega Friday tak", null, "2026-11-13", "Ravi")]
    [InlineData("Meera will fix the login bug next week", null, "2026-11-16", "Meera")]
    [InlineData("theek hai main kar dunga EOD", null, "2026-11-09", "me")]
    [InlineData("parso tak report chahiye", null, "2026-11-11", null)]
    public void Line_hints_read_priority_due_and_owner(string line, string? priority, string? due, string? owner)
    {
        var hint = LineHints.Read(line, Monday);
        Assert.Equal(priority, hint.Priority);
        Assert.Equal(due is null ? null : DateOnly.Parse(due, System.Globalization.CultureInfo.InvariantCulture), hint.Due);
        Assert.Equal(owner, hint.Owner);
    }

    [Theory]
    [InlineData("today's meeting was good")]
    [InlineData("kal meeting thi, sab theek tha")]
    [InlineData("It will rain tomorrow maybe")]
    public void Ordinary_lines_get_no_priority_or_owner(string line)
    {
        var hint = LineHints.Read(line, Monday);
        Assert.Null(hint.Priority);
        Assert.Null(hint.Owner);
    }

    [Fact]
    public void Next_weekday_said_on_that_day_means_a_week_later()
    {
        var friday = new DateOnly(2026, 11, 13);
        Assert.Equal(new DateOnly(2026, 11, 20), LineHints.Read("let's close it next Friday", friday).Due);
        Assert.Equal(friday, LineHints.Read("by Friday please", friday).Due);
        Assert.Equal("P0 · due Tue 10 Nov · you promised", LineHints.Read("P0 hai, main kar dunga kal tak", Monday).Describe());
    }

    // ------------------------------------------------------------------ shortcuts

    [Theory]
    [InlineData("Ctrl+Alt+P", 0x3u, (uint)'P')]
    [InlineData("ctrl + shift + f9", 0x6u, 0x78u)]
    [InlineData("Win+Alt+M", 0x9u, (uint)'M')]
    public void Shortcuts_parse(string text, uint modifiers, uint key)
    {
        var s = Shortcut.Parse(text);
        Assert.NotNull(s);
        Assert.Equal(modifiers, s.Value.Modifiers);
        Assert.Equal(key, s.Value.Key);
    }

    [Theory]
    [InlineData("P")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+Alt+Enter")]
    [InlineData("")]
    public void Bad_shortcuts_are_rejected(string text) => Assert.Null(Shortcut.Parse(text));

    // ------------------------------------------------------------------ usage meter

    [Fact]
    public void Usage_adds_up_per_engine_and_day()
    {
        var usage = new UsageStore(_db);
        usage.AddSpeech(Monday, "whisper.net small-q8_0", 30);
        usage.AddSpeech(Monday, "whisper.net small-q8_0", 45);
        usage.AddModel(Monday, "openai-compatible:gpt-4o-mini", 1000, 200);
        usage.AddModel(Monday.AddDays(-1), "openai-compatible:gpt-4o-mini", 500, 100);

        var today = usage.Between(Monday, Monday);
        var speech = Assert.Single(today, r => r.Kind == "speech");
        Assert.Equal(2, speech.Requests);
        Assert.Equal(75, speech.AudioSeconds);
        Assert.Equal(1200, Assert.Single(today, r => r.Kind == "model").Tokens);
        Assert.Equal(3, usage.Between(Monday.AddDays(-1), Monday).Count);
    }

    [Fact]
    public void Usage_meter_prices_and_warns_before_a_daily_limit()
    {
        var settings = new UsageSettings
        {
            Limits = [new UsageLimit { Engine = "groq", DailyAudioMinutes = 10, PricePerAudioHour = 0.12m }, new UsageLimit { Engine = "gpt-4o", DailyTokens = 10_000, PricePerMillionInputTokens = 1m, PricePerMillionOutputTokens = 4m }],
        };
        var rows = new[]
        {
            new UsageRow(Monday, "speech", "groq whisper-large-v3", 20, 9 * 60, 0, 0),
            new UsageRow(Monday, "model", "openai-compatible:gpt-4o-mini", 3, 0, 1_000, 500),
            new UsageRow(Monday, "speech", "whisper.net small-q8_0", 50, 3600, 0, 0),
        };

        var summary = UsageMeter.Summarise(rows, settings, rows);
        var groq = Assert.Single(summary, u => u.Engine.StartsWith("groq", StringComparison.Ordinal));
        Assert.Equal(0.018m, groq.Cost);                        // 9 min at 0.12 per hour
        Assert.Equal(0.9, groq.LimitShareToday!.Value, 3);
        Assert.Null(Assert.Single(summary, u => u.Engine.StartsWith("whisper.net", StringComparison.Ordinal)).Cost);   // local: free, no limit
        Assert.Equal(0.003m, Assert.Single(summary, u => u.Kind == "model").Cost);   // 1000 in at 1 + 500 out at 4 per million

        var warning = Assert.Single(UsageMeter.Warnings(rows, settings));
        Assert.Contains("90%", warning.Message, StringComparison.Ordinal);
        var over = UsageMeter.Warnings([rows[0] with { AudioSeconds = 11 * 60 }], settings);
        Assert.Contains("over today's limit", Assert.Single(over).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Metered_model_records_every_call()
    {
        var seen = new List<(string, long, long)>();
        var model = new MeteredNoteModel(new FakeNoteModel(_ => "{}"), (e, i, o) => seen.Add((e, i, o)));
        await model.ExtractAsync("p", "x", new System.Text.Json.Nodes.JsonObject(), CancellationToken.None);
        await model.ExtractAsync("p", "y", new System.Text.Json.Nodes.JsonObject(), CancellationToken.None);
        Assert.Equal([("fake", 100L, 50L), ("fake", 100L, 50L)], seen);
    }

    // ------------------------------------------------------------------ recordings

    private string Wav(double seconds, int rate = 44100, int channels = 2, double speechFrom = 0.5, double speechTo = 2.0, bool pcm16 = false)
    {
        var path = Path.Combine(_dir, $"rec-{Guid.NewGuid():N}.wav");
        using var writer = new WaveFileWriter(path, pcm16 ? new WaveFormat(rate, 16, channels) : WaveFormat.CreateIeeeFloatWaveFormat(rate, channels));
        var n = (int)(seconds * rate);
        for (var i = 0; i < n; i++)
        {
            var t = i / (double)rate;
            var v = t >= speechFrom && t < speechTo ? (float)(0.5 * Math.Sin(2 * Math.PI * 220 * t)) : 0f;
            for (var c = 0; c < channels; c++)
            {
                writer.WriteSample(v);
            }
        }

        return path;
    }

    /// <summary>Says "speech" when a frame is loud: enough to test the import plumbing without the Silero model.</summary>
    private sealed class LoudnessVad : IVoiceActivityDetector
    {
        public int FrameSamples => 512;

        public float SpeechProbability(ReadOnlySpan<float> frame)
        {
            double sum = 0;
            foreach (var s in frame)
            {
                sum += s * s;
            }

            return Math.Sqrt(sum / frame.Length) > 0.05 ? 0.95f : 0.02f;
        }

        public void Reset()
        {
        }
    }

    [Fact]
    public void Recordings_are_read_as_16k_mono()
    {
        var wav = Wav(3);
        Assert.Equal(3, AudioFiles.Duration(wav).TotalSeconds, 1);
        Assert.InRange(AudioFiles.ReadAll16kMono(wav).Length, 47_000, 49_000);
        Assert.True(AudioFiles.IsSupported("call.M4A"));
        Assert.False(AudioFiles.IsSupported("notes.txt"));
        var text = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(text, "not audio");
        Assert.Throws<NotSupportedException>(() => AudioFiles.Duration(text));
        Assert.Throws<FileNotFoundException>(() => AudioFiles.Duration(Path.Combine(_dir, "missing.mp3")));
    }

    [Fact]
    public void M4a_recordings_decode_through_media_foundation()
    {
        var wav = Wav(3, 44100, 2, pcm16: true);
        var m4a = Path.Combine(_dir, "call.m4a");
        try
        {
            using var reader = new WaveFileReader(wav);
            MediaFoundationEncoder.EncodeToAac(reader, m4a);
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            Assert.Skip("This Windows has no AAC encoder (N edition): " + e.Message);
        }

        Assert.Equal(3, AudioFiles.Duration(m4a).TotalSeconds, 0);
        Assert.InRange(AudioFiles.ReadAll16kMono(m4a).Length, 44_000, 52_000);
    }

    [Fact]
    public void Import_queues_the_speech_with_the_real_recording_time()
    {
        var wav = Wav(4, 16000, 1, speechFrom: 1.0, speechTo: 2.5);
        var spool = new ClipSpool(Path.Combine(_dir, "queue"));
        var recordedAt = new DateTimeOffset(2026, 10, 14, 11, 0, 0, TimeSpan.FromHours(5.5));
        var progress = new List<double>();

        var result = RecordingImport.Run(wav, recordedAt, new LoudnessVad(), spool, new CaptureSettings(), new SyncProgress(progress), TestContext.Current.CancellationToken);

        var clip = Assert.Single(spool.Pending());
        Assert.Equal(1, result.SpeechClips);
        Assert.InRange((clip.Start - recordedAt).TotalSeconds, 0.5, 1.2);   // speech began about 1 s in (pre-roll included)
        Assert.InRange((clip.End - recordedAt).TotalSeconds, 2.4, 3.6);
        Assert.Equal(1, progress[^1]);
    }

    private sealed class SyncProgress(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }

    // ------------------------------------------------------------------ translation

    [Fact]
    public async Task Translation_keeps_time_and_speaker_and_never_drops_a_line()
    {
        var conv = Conversation(new DateTimeOffset(2026, 11, 9, 11, 0, 0, TimeSpan.FromHours(5.5)), "kal tak fix kar dunga", "theek hai", "invoice API ka timeout badha do");
        var model = new FakeNoteModel(_ => """{"lines":["1. I will fix it by tomorrow","Okay"]}""");   // the third line is missing

        var result = await new TranscriptTranslator(_conversations, model).TranslateAsync(conv, "English", CancellationToken.None);

        Assert.Equal(3, result.Lines.Count);
        Assert.Matches(@"^\[11:00:00 call\] I will fix it by tomorrow$", result.Lines[0]);
        Assert.EndsWith("] Okay", result.Lines[1], StringComparison.Ordinal);
        Assert.EndsWith("] invoice API ka timeout badha do", result.Lines[2], StringComparison.Ordinal);
        Assert.Equal(1, result.Untranslated);
        Assert.Contains("1. kal tak fix kar dunga", model.Inputs[0], StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ commitments

    [Fact]
    public void Commitments_split_promises_and_rank_overdue_first()
    {
        var conv = Conversation(new DateTimeOffset(2026, 11, 2, 11, 0, 0, TimeSpan.FromHours(5.5)), "main kal tak bhej dunga");
        var topic = _notes.CreateTopic("Invoice API", "CRM", new DateOnly(2026, 11, 2));
        _notes.AddTopicUpdate(topic, new DateOnly(2026, 11, 2), conv, "Timeout", ["fix"], ["Abby", "Meera"]);
        Todo("Send the spec", "me", new DateOnly(2026, 11, 2), due: new DateOnly(2026, 11, 20), conversationId: conv);
        var overdue = Todo("Raise the gateway timeout", "me", new DateOnly(2026, 11, 2), due: new DateOnly(2026, 11, 6), conversationId: conv);
        Todo("Old idea", "me", new DateOnly(2026, 10, 1));
        Todo("Share test data", "Meera", new DateOnly(2026, 11, 3), due: new DateOnly(2026, 11, 10));

        var view = new CommitmentTracker(_conversations, _notes, new CommitmentSettings(), "Abby Kumar", Zone).Build(Monday);

        Assert.Equal(3, view.MadeByMe.Count);
        Assert.Equal(overdue.Id, view.MadeByMe[0].Todo.Id);
        Assert.Equal(CommitmentState.Overdue, view.MadeByMe[0].State);
        Assert.Equal("overdue 3 days", view.MadeByMe[0].StateText(Monday));
        Assert.Equal("Meera", view.MadeByMe[0].Counterparty);            // you were excluded from the people present
        Assert.Equal(CommitmentState.Stale, view.MadeByMe[1].State);     // no date for 39 days
        var owed = Assert.Single(view.MadeToMe);
        Assert.Equal("Meera", owed.Counterparty);
        Assert.Equal("due tomorrow", owed.StateText(Monday));
    }

    [Fact]
    public void Weekly_digest_lists_kept_new_owed_and_chase()
    {
        var kept = Todo("Fix login captcha", "me", new DateOnly(2026, 11, 3));
        _notes.UpdateTodo(kept.Id, new TodoChange(Status: TodoStatus.Done), null, byUser: true);
        Todo("Share test data", "Meera", new DateOnly(2026, 11, 4), due: new DateOnly(2026, 11, 5));

        var tracker = new CommitmentTracker(_conversations, _notes, new CommitmentSettings(), "Abby", Zone);
        var today = DateOnly.FromDateTime(DateTime.Now);
        var digest = tracker.Digest(today, CommitmentTracker.WeekStart(today));

        Assert.Contains("# Your commitments: week of", digest, StringComparison.Ordinal);
        Assert.Contains("## Promised to you (chase these)", digest, StringComparison.Ordinal);
        Assert.Contains("[P1] Share test data (by Meera · **overdue", digest, StringComparison.Ordinal);
        Assert.Contains("✓ [P1] Fix login captcha", digest, StringComparison.Ordinal);   // done today, so kept this week
        Assert.Contains("> kal tak bhej dunga", digest, StringComparison.Ordinal);
        Assert.Contains("Nothing open. Well done.", digest, StringComparison.Ordinal);
        Assert.Equal(new DateOnly(2026, 11, 9), CommitmentTracker.WeekStart(new DateOnly(2026, 11, 15)));
    }

    // ------------------------------------------------------------------ settings

    [Fact]
    public void New_settings_round_trip()
    {
        var path = Path.Combine(_dir, "settings.json");
        var saved = new SvaraSaarSettings
        {
            Usage = new UsageSettings { Currency = "₹", WarnAtPercent = 70, Limits = [new UsageLimit { Engine = "groq", DailyAudioMinutes = 480, PricePerAudioHour = 3.5m }] },
            Hotkeys = new HotkeySettings { Enabled = false, Pause = "Ctrl+Shift+F9" },
            Commitments = new CommitmentSettings { DigestDay = DayOfWeek.Friday, DigestHour = 17, StaleAfterDays = 10 },
        };
        SettingsFile.Save(path, saved);
        var loaded = SettingsFile.Load(path);

        Assert.Equal(saved.Hotkeys, loaded.Hotkeys);
        Assert.Equal(saved.Commitments, loaded.Commitments);
        Assert.Equal("₹", loaded.Usage.Currency);
        Assert.Equal(saved.Usage.Limits[0], Assert.Single(loaded.Usage.Limits));
    }
}
