namespace SvaraSaar.Core.Settings;

// Defaults are the values PA measured and recorded in its config (see the blueprint,
// "Tuned values worth keeping"). Re-measure them in the spike before changing them.

public sealed record SvaraSaarSettings
{
    public CaptureSettings Capture { get; init; } = new();
    public ScheduleSettings Schedule { get; init; } = new();
    public ConversationSettings Conversations { get; init; } = new();
    public SpeakerSettings Speakers { get; init; } = new();
    public SpeechSettings Speech { get; init; } = new();
    public MatchingSettings Matching { get; init; } = new();
    public NotesSettings Notes { get; init; } = new();
    public ConsentSettings Consent { get; init; } = new();
    public StartupSettings Startup { get; init; } = new();
    public AppearanceSettings Appearance { get; init; } = new();
    public PrivacySettings Privacy { get; init; } = new();
    public CalendarSettings Calendar { get; init; } = new();
    public TaskSyncSettings Tasks { get; init; } = new();
    public UsageSettings Usage { get; init; } = new();
    public HotkeySettings Hotkeys { get; init; } = new();
    public CommitmentSettings Commitments { get; init; } = new();
    public DictationSettings Dictation { get; init; } = new();
    public BackupSettings Backup { get; init; } = new();
    public ReminderSettings Reminders { get; init; } = new();

    public AlertSettings Alerts { get; init; } = new();

    public UpdateSettings Updates { get; init; } = new();
}

public sealed record CaptureSettings
{
    /// <summary>Speech starts when the VAD probability reaches this.</summary>
    public float VadOnThreshold { get; init; } = 0.5f;

    /// <summary>Speech continues while the probability stays above this (hysteresis).</summary>
    public float VadOffThreshold => Math.Max(0.05f, VadOnThreshold - 0.15f);

    public int PreRollMs { get; init; } = 300;

    /// <summary>Shorter speech (coughs, clicks) is dropped.</summary>
    public int MinSpeechMs { get; init; } = 600;

    /// <summary>This much silence ends a clip.</summary>
    public int SilenceEndMs { get; init; } = 900;

    /// <summary>Long speech is cut so Whisper always gets less than its 30 s window.</summary>
    public double MaxClipSeconds { get; init; } = 28;

    /// <summary>Also capture the call app's audio.</summary>
    public bool CaptureCalls { get; init; } = true;

    /// <summary>Only listen while a call app uses the microphone (SvaraSaar default; PA listened all day).</summary>
    public bool MeetingAwareOnly { get; init; } = true;

    /// <summary>Remove the call's voices from the mic with SvaraSaar's own echo canceller when Windows has none.</summary>
    public bool BuiltInEchoCancellation { get; init; } = true;

    /// <summary>More process names that count as call apps (besides Teams, Zoom, Webex, Slack, Discord and browsers).</summary>
    public IReadOnlyList<string> ExtraCallApps { get; init; } = [];

    /// <summary>Days to keep audio after it becomes text. 0 = delete straight away.</summary>
    public int KeepAudioDays { get; init; }
}

public sealed record TimeWindow(TimeOnly Start, TimeOnly End, bool Enabled = true)
{
    /// <summary>True when <paramref name="time"/> is inside the window; windows may cross midnight.</summary>
    public bool Contains(TimeOnly time) =>
        Start <= End ? time >= Start && time < End : time >= Start || time < End;
}

public sealed record ScheduleSettings
{
    public TimeWindow WorkHours { get; init; } = new(new TimeOnly(9, 0), new TimeOnly(20, 0));

    // A list, not a set: settings.json must round-trip, and System.Text.Json cannot create an IReadOnlySet.
    public IReadOnlyList<DayOfWeek> WorkDays { get; init; } =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday];

    public TimeWindow Lunch { get; init; } = new(new TimeOnly(13, 30), new TimeOnly(14, 15), Enabled: false);

    /// <summary>On battery, queue speech and transcribe locally only on the charger.</summary>
    public bool DeferOnBattery { get; init; } = true;
}

public sealed record ConversationSettings
{
    /// <summary>Silence longer than this starts a new conversation.</summary>
    public double GapMinutes { get; init; } = 4;

    /// <summary>A non-stop talk is cut into parts of this length so notes arrive during long calls.</summary>
    public double MaxPartMinutes { get; init; } = 20;

    /// <summary>Shorter conversations are marked small talk without calling any AI.</summary>
    public int MinWordsForNotes { get; init; } = 25;

    public bool OfficeOnly { get; init; } = true;
}

public sealed record SpeakerSettings
{
    public bool Enabled { get; init; } = true;
    public double MatchThreshold { get; init; } = 0.50;
    public double StayBonus { get; init; } = 0.08;
    public double MinFingerprintSeconds { get; init; } = 1.2;
    public double MinNewPersonSeconds { get; init; } = 2.5;
    public string MyName { get; init; } = "Me";
}

public sealed record SpeechSettings
{
    /// <summary>
    /// Whisper language; "" detects it for each piece of speech. Forcing "hi" (PA's choice) turned a real mixed
    /// Gujarati/Hindi call (12 Nov) and an English bench sentence into garbled Devanagari with the small model,
    /// so detection is the default and a fixed language is the user's choice.
    /// </summary>
    public string Language { get; init; } = "";

    public string LocalModel { get; init; } = "small";

    /// <summary>Where local Whisper runs: "auto" (the GPU when there is one, else the CPU), "gpu" or "cpu".</summary>
    public string Accelerator { get; init; } = "auto";

    /// <summary>Product names, people and terms passed to Whisper as a prompt.</summary>
    public string Vocabulary { get; init; } = "";

    /// <summary>Cloud speech-to-text is opt-in in SvaraSaar (PA defaulted to Groq).</summary>
    public bool CloudEnabled { get; init; }

    /// <summary>After a non-rate-limit cloud error, use the local engine for this long.</summary>
    public TimeSpan CloudErrorCooldown { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Whisper segments with no-speech probability above this AND log-prob below
    /// <see cref="HallucinationMaxLogProb"/> are dropped.</summary>
    public double HallucinationNoSpeechProb { get; init; } = 0.6;

    public double HallucinationMaxLogProb { get; init; } = -1.0;
}

public sealed record MatchingSettings
{
    /// <summary>A topic title this similar continues an existing topic.</summary>
    public double TopicContinue { get; init; } = 0.75;

    /// <summary>A to-do title this similar is the same to-do.</summary>
    public double SameTodo { get; init; } = 0.8;

    /// <summary>Fuzzy match needed for an evidence quote to count as found.</summary>
    public double EvidenceQuote { get; init; } = 0.8;

    /// <summary>Confidence is multiplied by this when the evidence quote is not in the transcript.</summary>
    public double MissingEvidencePenalty { get; init; } = 0.6;
}
