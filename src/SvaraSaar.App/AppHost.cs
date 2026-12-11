using Microsoft.Data.Sqlite;
using SvaraSaar.Ai;
using SvaraSaar.Audio;
using SvaraSaar.Core;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;
using SvaraSaar.Integrations;
using SvaraSaar.Pipeline;

namespace SvaraSaar.App;

/// <summary>
/// Everything the app runs: settings, the encrypted database, models, meeting-aware listening and the
/// transcription worker. The pipeline uses its own database connection on background threads; pages use
/// <see cref="Ui"/> on the UI thread (SQLite WAL lets both work at once). Events fire on background
/// threads; pages marshal to the UI thread themselves.
/// </summary>
public sealed partial class AppHost : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private SqliteConnection? _pipelineDb;
    private SpeechEngines? _engines;
    private MeetingAwareSession? _session;
    private TranscriptionWorker? _worker;
    private ClipSpool? _spool;
    private Task? _workerLoop;

    public AppHost()
    {
        Paths = new AppPaths();
        Paths.EnsureCreated();
        AppLog.Start(Paths.LogsDir);
        AppLog.Info($"SvaraSaar {typeof(AppHost).Assembly.GetName().Version} starting");
        Settings = SettingsFile.Load(Paths.SettingsPath);
        var key = DatabaseKey.GetOrCreate(Paths.DatabaseKeyPath);
        DbKey = key;
        RestoreOutcome = ApplyPendingRestore(Paths, key);    // before anything opens the database
        UiDb = SvaraSaarDatabase.Open(Paths.DatabasePath, key);
        Ui = new UiStores(new ConversationStore(UiDb, Settings.Conversations), new NotesStore(UiDb), new SpeakerStore(UiDb));
        Events = new EventLog(SvaraSaarDatabase.Open(Paths.DatabasePath, key), ownsConnection: true);   // own connection: written from any thread
        var reset = Ui.Conversations.RecoverInterrupted();
        if (reset > 0)
        {
            AppLog.Info($"{reset} conversation(s) were being turned into notes when SvaraSaar stopped; they will be processed again");
        }

        if (Settings.Startup.LowPriority)
        {
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            me.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;   // audio capture threads keep their MMCSS priority
        }
    }

    /// <summary>Something changed: status, a new transcript line, notes. Background thread.</summary>
    public event EventHandler? Changed;

    public AppPaths Paths { get; }

    public SvaraSaarSettings Settings { get; private set; }

    public SqliteConnection UiDb { get; }

    public UiStores Ui { get; }

    /// <summary>Starting, downloading, listening, waiting for a call ... for the status card.</summary>
    public string StatusText { get; private set; } = "Starting…";

    public SessionStatus? Session => _session?.Status;

    public IReadOnlyList<WasapiAudioCapture> Captures => _session?.Captures.OfType<WasapiAudioCapture>().ToList() ?? [];

    public int QueueLength => _worker?.QueueLength ?? 0;

    public bool EchoCancelling => _session?.EchoCancelling == true;

    private AcceleratorInfo? _accelerators;

    /// <summary>Where Whisper runs now, for the Today page: "GPU (Vulkan)" or "CPU".</summary>
    public static string SpeechRuntime => Speech.WhisperRuntime.Describe();

    /// <summary>This PC's GPUs and NPU, and where speech-to-text runs, for Settings.</summary>
    public string AcceleratorSummary()
    {
        var a = _accelerators ??= Accelerators.Detect();
        var gpu = a.Gpus.Count == 0 ? "no GPU found" : "GPU: " + string.Join(", ", a.Gpus);
        var npu = a.HasNpu
            ? $"NPU: {string.Join(", ", a.Npus)} (found; Whisper does not run on NPUs yet, so the GPU is used)"
            : "NPU: none";
        return $"This PC: {gpu} · {npu} · speech-to-text runs on: {SpeechRuntime}.";
    }

    /// <summary>Why speech-to-text is waiting (for example on battery), or null.</summary>
    public string? TranscriptionHeld => _worker?.Held;

    public bool PrivateMode { get; private set; }

    public bool ManualPause { get; private set; }

    public string? StartError { get; private set; }

    private string DbKey { get; }

    private readonly TaskCompletionSource _welcomeDone = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The model being downloaded right now (first run), or null.</summary>
    public ModelDownloadState? Download { get; private set; }

    /// <summary>Set when a model download failed (no network); the welcome page shows it and offers a retry.</summary>
    public string? DownloadError { get; private set; }

    public Task PrefetchTask { get; private set; } = Task.CompletedTask;

    /// <summary>The configured task tracker, or null when none is set up (no target or no token).</summary>
    public Integrations.ITaskSync? TaskTracker() =>
        Integrations.TaskTrackers.Create(Settings.Tasks, new SecretStore(Paths.SecretsPath).Get("tasks-token"), CalendarHttp);

    /// <summary>Send one to-do to the tracker (user action). Returns the new item's id.</summary>
    public async Task<string> SendTodoAsync(long todoId)
    {
        var tracker = TaskTracker() ?? throw new InvalidOperationException("No task tracker is set up (Settings → Task sync).");
        var todo = Ui.Notes.GetTodo(todoId) ?? throw new KeyNotFoundException($"to-do {todoId} not found");
        if (todo.ExternalId is not null)
        {
            return todo.ExternalId;
        }

        var id = await tracker.PushAsync(todo, _stop.Token).ConfigureAwait(false);
        Ui.Notes.SetExternalId(todoId, id, tracker.Name);
        Events.Log("todo_sent", $"T{todoId} -> {tracker.Name} {id}");
        return id;
    }

    /// <summary>A linked to-do changed status here: close (or reopen) the tracker item too. Failures are logged, not fatal.</summary>
    public async Task SyncTodoStatusAsync(long todoId)
    {
        if (Ui.Notes.GetTodo(todoId) is not { ExternalId: not null } todo || TaskTracker() is not { } tracker)
        {
            return;
        }

        try
        {
            await tracker.UpdateStatusAsync(todo, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            AppLog.Error($"could not update {todo.ExternalId}", e);
        }
    }

    private static readonly HttpClient CalendarHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly HashSet<string> _briefed = [];

    /// <summary>The latest pre-meeting brief (for the Today page), or null.</summary>
    public string? NextBrief { get; private set; }

    /// <summary>Shown as a notification when a brief is ready (set by the app).</summary>
    public Action<string, string>? Notify { get; set; }

    /// <summary>Shows a call notice (with buttons) when set by the app; otherwise call notices use <see cref="Notify"/>.</summary>
    public Action<Pipeline.SessionNotice>? CallNotice { get; set; }

    /// <summary>Sync the calendar every 15 minutes and prepare briefs shortly before meetings (every minute).</summary>
    private async Task RunCalendarLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        var lastSync = DateTimeOffset.MinValue;
        try
        {
            do
            {
                if (new SecretStore(Paths.SecretsPath).Get(Integrations.CalendarSync.SecretName) is not { } url ||
                    !Uri.TryCreate(url, UriKind.Absolute, out var uri))
                {
                    continue;
                }

                try
                {
                    using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
                    var calendar = new CalendarStore(db);
                    var now = DateTimeOffset.UtcNow;
                    if (now - lastSync > TimeSpan.FromMinutes(15))
                    {
                        var count = await new Integrations.CalendarSync(CalendarHttp, calendar).SyncAsync(uri, now, _stop.Token).ConfigureAwait(false);
                        lastSync = now;
                        AppLog.Info($"calendar synced: {count} meeting(s) in the next week");
                    }

                    foreach (var m in calendar.Upcoming(now, TimeSpan.FromMinutes(Settings.Calendar.BriefMinutesBefore)))
                    {
                        if (_briefed.Add(m.Uid + m.Start.ToString("O", System.Globalization.CultureInfo.InvariantCulture)) &&
                            new PreMeetingBrief(new ConversationStore(db, Settings.Conversations), new NotesStore(db))
                                .Build(m, DateOnly.FromDateTime(DateTime.Now)) is { } brief)
                        {
                            NextBrief = brief;
                            Notify?.Invoke($"Before {m.Title}", brief);
                            Raise();
                        }
                    }
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or SqliteException or FormatException)
                {
                    AppLog.Error("calendar sync failed", e);
                }
            }
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Apply the retention rules now and every six hours while SvaraSaar runs.</summary>
    // ------------------------------------------------------------------ team workspace

    private readonly Lock _teamLock = new();

    private T Team<T>(Func<TeamWorkspace, TeamStore, T> work)
    {
        lock (_teamLock)
        {
            using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
            var store = new TeamStore(db);
            return work(new TeamWorkspace(store, new NotesStore(db), new SecretStore(Paths.SecretsPath)), store);
        }
    }

    /// <summary>The settings in force: the user's, made at least as strict as the team admin's signed rules.</summary>
    public SvaraSaarSettings EffectiveSettings()
    {
        var policy = TeamPolicyInForce();
        return policy is null ? Settings : Settings with { Privacy = policy.Apply(Settings.Privacy), Consent = policy.Apply(Settings.Consent) };
    }

    public TeamPolicy? TeamPolicyInForce() => Team((w, _) => w.Policy());

    public TeamState? TeamState() => Team((_, s) => s.State());

    public IReadOnlyList<TeamMember> TeamMembers() => Team((_, s) => s.Members());

    public IReadOnlyList<TeamItem> TeamItems() => Team((_, s) => s.Items());

    public IReadOnlyList<SharedTopic> MySharedTopics() => Team((_, s) => s.SharedTopics().Where(t => !t.Unshared).ToList());

    public bool IsTopicShared(long topicId) => Team((_, s) => s.IsShared(topicId));

    public string CreateTeam(string name, string folder, string memberName)
    {
        var invite = Team((w, _) => w.Create(name, folder, memberName));
        Events.Log("team_created", name);
        Raise();
        return invite.Encode();
    }

    public void JoinTeam(string invite, string folder, string memberName)
    {
        var state = Team((w, _) => w.Join(invite, folder, memberName));
        Events.Log("team_joined", state.Name);
        ApplyPolicyNow();
        Raise();
    }

    public string TeamInvite() => Team((w, _) => w.Invite()).Encode();

    public void LeaveTeam()
    {
        var name = TeamState()?.Name;
        Team((w, _) =>
        {
            w.Leave();
            return 0;
        });
        Events.Log("team_left", name);
        Raise();
    }

    /// <summary>Share a topic with the team or stop sharing it, then sync.</summary>
    public async Task ShareTopicAsync(long topicId, bool share)
    {
        Team((_, s) =>
        {
            if (share)
            {
                s.Share(topicId);
            }
            else
            {
                s.Unshare(topicId);
            }

            return 0;
        });
        Events.Log(share ? "topic_shared" : "topic_unshared", $"#{topicId}");
        await Task.Run(SyncTeam).ConfigureAwait(false);
    }

    public void SetTeamPolicy(TeamPolicy policy)
    {
        Team((w, _) =>
        {
            w.SetPolicy(policy);
            return 0;
        });
        Events.Log("team_policy_changed", policy.Describe());
        ApplyPolicyNow();
        Raise();
    }

    public TeamSyncResult SyncTeam()
    {
        var before = TeamPolicyInForce();
        var result = Team((w, _) => w.Sync());
        if (result.Policy is not null && result.Policy != before)
        {
            Events.Log("team_policy_received", result.Policy.Describe());
            ApplyPolicyNow();
        }

        Raise();
        return result;
    }

    /// <summary>A new team policy takes effect for masking at once; retention and the consent prompt follow at the next run/start.</summary>
    private void ApplyPolicyNow()
    {
        if (_worker is not null)
        {
            _worker.Redact = EffectiveSettings().Privacy.RedactTranscripts;
        }
    }

    private async Task RunTeamLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        try
        {
            do
            {
                if (TeamState() is null)
                {
                    continue;
                }

                try
                {
                    SyncTeam();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException or SqliteException)
                {
                    AppLog.Error("team sync failed", e);
                }
            }
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ------------------------------------------------------------------ compliance mode

    private readonly Lock _ledgerLock = new();

    private T Ledger<T>(Func<ComplianceLedger, T> work)
    {
        lock (_ledgerLock)
        {
            using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
            return work(new ComplianceLedger(db));
        }
    }

    public ComplianceStatus ComplianceStatus() => Ledger(l => l.Status());

    /// <summary>Turn compliance mode on or off. Both are recorded in the audit trail.</summary>
    public void SetCompliance(bool on)
    {
        Ledger(l =>
        {
            l.SetEnabled(on);
            return 0;
        });
        Events.Log(on ? "compliance_on" : "compliance_off");
        Raise();
    }

    public ComplianceCheck VerifyCompliance() => Ledger(l =>
    {
        l.Seal();
        return l.Verify();
    });

    public IReadOnlyList<AuditEntry> AuditTrail(int limit = 200) => Ledger(l => l.Recent(limit));

    /// <summary>The audit trail and a verification summary as JSON lines in the exports folder.</summary>
    public string ExportAudit() => Ledger(l => l.Export(Paths.ExportsDir));

    /// <summary>While compliance mode is on, seal new audit records into the hash chain every minute.</summary>
    private async Task RunSealLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            do
            {
                try
                {
                    Ledger(l => l.Enabled || l.Status().Unsealed > 0 ? l.Seal() : 0);
                }
                catch (SqliteException e)
                {
                    AppLog.Error("sealing the audit trail failed", e);
                }
            }
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ------------------------------------------------------------------ commitments

    private CommitmentTracker Tracker(SqliteConnection db) =>
        new(new ConversationStore(db, Settings.Conversations), new NotesStore(db), Settings.Commitments, Settings.Notes.MyName);

    /// <summary>Promises you made and promises made to you, with this week's kept and new counts.</summary>
    public CommitmentsView Commitments()
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        return Tracker(db).Build(DateOnly.FromDateTime(DateTime.Now));
    }

    /// <summary>The weekly digest as Markdown: last week (Monday to Sunday), or this week so far.</summary>
    public string CommitmentDigest(bool lastWeek)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var start = CommitmentTracker.WeekStart(today).AddDays(lastWeek ? -7 : 0);
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        return Tracker(db).Digest(today, start);
    }

    /// <summary>Once a week, on the chosen day and hour, a notification sums up last week's commitments.</summary>
    private async Task RunDigestLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        try
        {
            do
            {
                var now = DateTime.Now;
                var rules = Settings.Commitments;
                if (!rules.WeeklyDigest || now.DayOfWeek != rules.DigestDay || now.Hour < rules.DigestHour)
                {
                    continue;
                }

                try
                {
                    var today = DateOnly.FromDateTime(now);
                    var lastWeek = CommitmentTracker.WeekStart(today).AddDays(-7);
                    var key = lastWeek.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                    if (Events.Recent(20, "commitments_digest").Any(e => e.Detail == key))
                    {
                        continue;
                    }

                    using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
                    var v = Tracker(db).Build(today, lastWeek);
                    Events.Log("commitments_digest", key);
                    Notify?.Invoke("Your week's commitments",
                        $"Kept {v.KeptThisWeek.Count} last week. You owe {v.MadeByMe.Count} ({v.Overdue} overdue); others owe you {v.MadeToMe.Count}. Open Commitments for the digest.");
                }
                catch (SqliteException e)
                {
                    AppLog.Error("commitments digest failed", e);
                }
            }
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RunRetentionLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        try
        {
            do
            {
            try
            {
                using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
                var r = Retention.Apply(db, EffectiveSettings().Privacy, DateTimeOffset.UtcNow);
                if (r.Total > 0)
                {
                    AppLog.Info($"retention removed {r.Total} item(s)");
                    Raise();
                }
            }
            catch (SqliteException e)
            {
                AppLog.Error("retention failed", e);
            }
            }
            while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // SvaraSaar is closing.
        }
    }

    /// <summary>The welcome was finished: save its choices and start listening.</summary>
    public void CompleteWelcome(SvaraSaarSettings chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        SaveSettings(chosen with { Appearance = chosen.Appearance with { WelcomeDone = true } });
        Events.Log("welcome_completed", $"consent prompt {(chosen.Consent.AskEachMeeting ? "on" : "off")}");
        _welcomeDone.TrySetResult();
    }

    /// <summary>Download every model the default setup needs (first run). Safe to call again after a failure.</summary>
    public Task PrefetchModelsAsync()
    {
        PrefetchTask = Task.Run(async () =>
        {
            DownloadError = null;
            var store = SpeechEngines.Store(Paths);
            var whisper = Settings.Speech.LocalModel == "small" ? "small-q8_0" : Settings.Speech.LocalModel;
            try
            {
                foreach (var m in new[] { Core.Models.ModelCatalog.SileroVad, Core.Models.ModelCatalog.WhisperModel(whisper), Core.Models.ModelCatalog.SpeakerCamPlus })
                {
                    await SpeechEngines.EnsureAsync(store, m, _stop.Token).ConfigureAwait(false);
                }

                Download = null;
                Report("Speech models ready");
            }
            catch (HttpRequestException e)
            {
                DownloadError = "Could not download the speech models: " + e.Message + ". Check the internet connection and try again.";
                AppLog.Error("model download failed", e);
                Raise();
            }
        });
        return PrefetchTask;
    }

    /// <summary>Load models (downloading on first run) and start meeting-aware listening.</summary>
    public async Task StartAsync()
    {
        _ = RunReminderLoopAsync();     // reminders need no speech models: they run even if those fail to load
        try
        {
            SpeechEngines.Log = message => Report(message.Trim());
            SpeechEngines.Downloading = (model, p) =>
            {
                Download = new ModelDownloadState(model.Purpose, model.FileName, p.Bytes, p.Total ?? model.ApproxBytes);
                Raise();
            };
            if (!Settings.Appearance.WelcomeDone)
            {
                // First run: fetch the models while the welcome is read, but listen only after it is finished.
                Report("Downloading speech models…");
                var prefetch = PrefetchModelsAsync();
                await _welcomeDone.Task.WaitAsync(_stop.Token).ConfigureAwait(false);
                await prefetch.ConfigureAwait(false);
            }

            Download = null;
            Report("Loading speech models…");
            _engines = await SpeechEngines.LoadAsync(Paths, Settings.Speech, Settings.Speech.LocalModel == "small" ? "small-q8_0" : Settings.Speech.LocalModel,
                _stop.Token, Settings.Speakers).ConfigureAwait(false);
            _pipelineDb = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
            var conversations = new ConversationStore(_pipelineDb, Settings.Conversations);
            var spool = _spool = new ClipSpool(Paths.QueueDir);
            _worker = new TranscriptionWorker(spool, _engines.Router, conversations,
                Settings.Capture.KeepAudioDays > 0 ? Paths.AudioDir : null, _engines.Tracking(_pipelineDb, Settings.Speakers));
            _worker.LineSaved += (_, line) =>
            {
                Raise();
                CheckWatchWords(line);
            };
            var usage = new UsageStore(_pipelineDb);
            _worker.Transcribed += (_, u) => RecordSpeechUsage(usage, u);
            _worker.Failed += (_, f) =>
            {
                AppLog.Error("speech window failed", f.Error);
                Report($"A speech window failed: {f.Error.Message}");
            };
            var router = _engines.Router;
            _worker.HoldReason = () => BatteryPolicy.HoldReason(Settings.Schedule.DeferOnBattery, PowerStatus.Read(), router.CloudReady);
            _worker.Redact = EffectiveSettings().Privacy.RedactTranscripts;
            _ = RunRetentionLoopAsync();
            _ = RunCalendarLoopAsync();
            _ = RunDigestLoopAsync();
            _ = RunNotesReadyLoopAsync();
            _ = RunSealLoopAsync();
            _ = RunTeamLoopAsync();
            _ = RunMeaningLoopAsync();
            _ = RunBackupLoopAsync();
            _ = RunUpdateLoopAsync();
            _ = RunBuiltInLoopAsync();
            _session = new MeetingAwareSession(EffectiveSettings(), spool, _engines.NewVad, new MicUsageProbe(CallApps),
                app => CallCaptures.For(app, Settings.Capture));
            _session.Audit = (kind, detail) => Events.Log(kind, detail);
            _session.Notice += (_, n) =>
            {
                if (CallNotice is { } show)
                {
                    show(n);
                    return;
                }

                var (title, message) = n.Text(TimeZoneInfo.Local, StartNotesShortcut);
                Notify?.Invoke(title, message);
            };
            if (Settings.Capture.BuiltInEchoCancellation && EchoCanceller.IsAvailable())
            {
                _session.EchoFactory = () => new EchoCanceller();
            }
            _session.Meeting += (_, e) => MeetingChanged?.Invoke(this, e);
            _session.ClipQueued += (_, _) => { _worker.Wake(); Raise(); };
            _session.StatusChanged += (_, s) => Report(Describe(s));
            _workerLoop = _worker.RunAsync(_stop.Token);
            await _session.StartAsync(_stop.Token).ConfigureAwait(false);
            Report(Describe(_session.Status));
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // Show any start-up failure on the Today page instead of crashing.
        catch (Exception e)
#pragma warning restore CA1031
        {
            StartError = e.Message;
            AppLog.Error("start failed", e);
            Report("Could not start listening: " + e.Message);
        }
    }

    public async Task SetPrivateAsync(bool on)
    {
        PrivateMode = on;
        if (_session is not null)
        {
            await _session.SetPrivateAsync(on).ConfigureAwait(false);
        }

        Raise();
    }

    public async Task SetManualPauseAsync(bool on)
    {
        ManualPause = on;
        if (_session is not null)
        {
            await _session.SetManualPauseAsync(on).ConfigureAwait(false);
        }

        Raise();
    }

    /// <summary>A meeting started or ended (background thread).</summary>
    public event EventHandler<Core.Meetings.MeetingEvent>? MeetingChanged;

    /// <summary>The audit trail (consent, meetings, marked moments, exports). Thread-safe.</summary>
    public EventLog Events { get; }

    public async Task ConfirmConsentAsync()
    {
        if (_session is not null)
        {
            await _session.ConfirmConsentAsync().ConfigureAwait(false);
        }

        Raise();
    }

    public async Task DeclineMeetingAsync()
    {
        if (_session is not null)
        {
            await _session.DeclineMeetingAsync().ConfigureAwait(false);
        }

        Raise();
    }

    /// <summary>Remember this moment of the meeting; it is listed in the day's hand-off with what was said.</summary>
    // ------------------------------------------------------------------ dictation

    private DictationSession? _dictation;

    public bool Dictating => _dictation is not null;

    public double DictationSeconds => _dictation?.Seconds ?? 0;

    public float DictationLevel => _dictation?.Level ?? 0;

    public bool DictationFull => _dictation?.Full == true;

    /// <summary>Open the microphone for dictation. Returns why not, or null when it started.</summary>
    public async Task<string?> StartDictationAsync()
    {
        if (!Settings.Dictation.Enabled)
        {
            return "Dictation is off in Settings.";
        }

        if (PrivateMode)
        {
            return "Private mode is on: nothing is heard.";
        }

        if (_engines is null)
        {
            return "Speech models are still loading.";
        }

        if (_dictation is not null)
        {
            return null;
        }

        var session = new DictationSession(Settings.Dictation.MaxSeconds);
        _dictation = session;
        try
        {
            await session.StartAsync(null, _stop.Token).ConfigureAwait(false);
            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _dictation = null;
            await session.DisposeAsync().ConfigureAwait(false);
            AppLog.Error("dictation microphone failed", e);
            return "Could not open the microphone: " + e.Message;
        }
    }

    /// <summary>Close the microphone and turn the recording into text (nothing is saved).</summary>
    public async Task<DictationResult?> StopDictationAsync()
    {
        if (_dictation is not { } session || _engines is not { } engines)
        {
            return null;
        }

        _dictation = null;
        var audio = await session.StopAsync().ConfigureAwait(false);
        await session.DisposeAsync().ConfigureAwait(false);
        return await Task.Run(async () =>
        {
            using var vad = engines.NewVad();
            var result = await DictationSession.TranscribeAsync(audio, vad, engines.Router, Settings.Dictation, _stop.Token).ConfigureAwait(false);
            if (result.SpeechSeconds > 0)
            {
                lock (_usageLock)
                {
                    using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
                    var store = new UsageStore(db);
                    store.AddSpeech(DateOnly.FromDateTime(DateTime.Now), result.Engine, result.SpeechSeconds);
                    WarnAboutUsage(store);
                }
            }

            return result;
        }).ConfigureAwait(false);
    }

    /// <summary>Throw the recording away (another key was pressed with the hold key).</summary>
    public async Task CancelDictationAsync()
    {
        if (_dictation is { } session)
        {
            _dictation = null;
            await session.StopAsync().ConfigureAwait(false);
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>True once speech models are loaded and recordings can be imported.</summary>
    public bool CanImport => _engines is not null && _spool is not null && _worker is not null;

    /// <summary>
    /// Import a recording (WAV, MP3, M4A, AAC, WMA, MP4): its speech joins the queue with the time it was really
    /// recorded, then is transcribed and noted like a call. Runs off the UI thread.
    /// </summary>
    public async Task<RecordingImportResult> ImportRecordingAsync(string path, DateTimeOffset recordedAt, IProgress<double>? progress = null)
    {
        if (_engines is not { } engines || _spool is not { } spool || _worker is not { } worker)
        {
            throw new InvalidOperationException("SvaraSaar is still loading its speech models. Try again in a moment.");
        }

        var result = await Task.Run(() =>
        {
            using var vad = engines.NewVad();
            return RecordingImport.Run(path, recordedAt, vad, spool, Settings.Capture, progress, _stop.Token);
        }).ConfigureAwait(false);
        Events.Log("recording_imported", $"{result.File}: {result.Length:h\\:mm\\:ss}, {result.SpeechClips} speech clips, recorded {result.Start:yyyy-MM-dd HH:mm}");
        worker.Wake();
        Raise();
        return result;
    }

    public void MarkMoment()
    {
        Events.Log("moment_marked", Session?.Meeting?.AppName ?? "");
        Raise();
    }

    /// <summary>Export everything to a ZIP in the exports folder. Returns the result to show.</summary>
    public ExportResult ExportAll()
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        return DataPortability.ExportAll(db, DataPortability.DefaultExportPath(Paths));
    }

    /// <summary>
    /// Stop listening, close every connection and erase all personal data. The host cannot be used afterwards:
    /// the app restarts with an empty database.
    /// </summary>
    public async Task<DeleteResult> DeleteAllAsync()
    {
        var backupFolder = BackupFolder;
        await DisposeAsync().ConfigureAwait(false);
        return DataPortability.DeleteAll(Paths, backupFolder);
    }

    /// <summary>True when a note-making model is configured (otherwise Claude Code makes notes over MCP).</summary>
    public bool CanMakeNotes => Settings.Notes.Engine switch
    {
        NotesEngine.OpenAiCompatible => Settings.Notes is { Endpoint: not null } n && n.Model.Length > 0,
        NotesEngine.BuiltIn => BuiltIn.Ready,
        _ => false,
    };

    private ChatClientNoteModel CreateModel()
    {
        if (Settings.Notes.Engine == NotesEngine.BuiltIn)
        {
            return BuiltInModel();
        }

        var key = Settings.Notes.ApiKeyName is { } name ? new SecretStore(Paths.SecretsPath).Get(name) : null;
        return ChatClientNoteModel.ForOpenAiCompatible(Settings.Notes.Endpoint!, Settings.Notes.Model, key);
    }

    // ------------------------------------------------------------------ usage meter

    private readonly Lock _usageLock = new();
    private readonly HashSet<string> _usageWarned = [];

    /// <summary>Every model call counts its tokens in the usage meter.</summary>
    private MeteredNoteModel Metered(INoteModel model) => new(model, (engine, input, output) =>
    {
        lock (_usageLock)
        {
            using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
            var store = new UsageStore(db);
            store.AddModel(DateOnly.FromDateTime(DateTime.Now), engine, input, output);
            WarnAboutUsage(store);
        }
    });

    private void RecordSpeechUsage(UsageStore store, SpeechUsage usage)
    {
        lock (_usageLock)
        {
            store.AddSpeech(DateOnly.FromDateTime(usage.At.LocalDateTime), usage.Engine, usage.AudioSeconds);
            WarnAboutUsage(store);
        }
    }

    /// <summary>Notify once a day per engine when a limit is near, and once more when it is passed.</summary>
    private void WarnAboutUsage(UsageStore store)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        foreach (var w in UsageMeter.Warnings(store.Between(today, today), Settings.Usage))
        {
            if (_usageWarned.Add($"{today:yyyy-MM-dd}|{w.Engine}|{(w.Share >= 1 ? "over" : "near")}"))
            {
                Events.Log("usage_warning", w.Message);
                Notify?.Invoke("SvaraSaar usage", w.Message);
            }
        }
    }

    /// <summary>Usage per engine over the last <paramref name="days"/> days, with today's share of each limit.</summary>
    public IReadOnlyList<EngineUsage> UsageSummary(int days)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var store = new UsageStore(db);
        return UsageMeter.Summarise(store.Between(today.AddDays(1 - days), today), Settings.Usage, store.Between(today, today));
    }

    /// <summary>Answer a question about today's meetings with the configured model.</summary>
    public async Task<MeetingAnswer> AskAsync(string question)
    {
        if (!CanMakeNotes)
        {
            return new MeetingAnswer("No model is set. Ask in Claude Code (connected to SvaraSaar), or set a model in Settings.", [], []);
        }

        using var model = CreateModel();
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        return await new MeetingAssistant(new ConversationStore(db, Settings.Conversations), new NotesStore(db), Metered(model))
            .AskAsync(question, null, _stop.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// Ask across all meetings: the matching moments, plus a cited answer when a notes model is set.
    /// <paramref name="from"/>/<paramref name="to"/> override the dates read from the question.
    /// </summary>
    public async Task<RecallAnswer> AskAllAsync(string question, DateOnly? from = null, DateOnly? to = null)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var conversations = new ConversationStore(db, Settings.Conversations);
        var people = new SpeakerStore(db).People(0).Select(p => p.Name).Where(n => !SpeakerStore.IsPlaceholder(n)).ToList();
        using var model = CanMakeNotes ? CreateModel() : null;
        var recall = new MeetingRecall(db);
        var meaning = _embedder is { } e && Settings.Notes.MeaningSearch ? new MeaningSearch(new MeaningIndexStore(db), recall, e) : null;
        return await new MeetingRecallAssistant(recall, conversations, model is null ? null : Metered(model), meaning)
            .AskAsync(question, DateOnly.FromDateTime(DateTime.Now), _stop.Token, people, from, to).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ meaning search

    private SentenceEmbedder? _embedder;

    /// <summary>For the Ask page: "on · 1,234 pieces", "preparing: 40%", "off", "waiting for the charger".</summary>
    public string MeaningStatus { get; private set; } = "starting";

    public bool MeaningReady => _embedder is not null && Settings.Notes.MeaningSearch;

    /// <summary>Download the meaning model once, then index new transcript pieces, notes and to-dos as they settle.</summary>
    private async Task RunMeaningLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var delay = TimeSpan.FromMinutes(2);
                try
                {
                    if (!Settings.Notes.MeaningSearch)
                    {
                        MeaningStatus = "off";
                    }
                    else
                    {
                        if (_embedder is null)
                        {
                            var store = SpeechEngines.Store(Paths);
                            var progress = new Progress<Core.Models.DownloadProgress>(p => MeaningStatus = p.Total is > 0 ? $"preparing: {p.Bytes * 100 / p.Total:0}%" : "preparing");
                            MeaningStatus = "preparing";
                            var modelPath = await store.EnsureAsync(Core.Models.ModelCatalog.MeaningModel, progress, _stop.Token).ConfigureAwait(false);
                            var tokenizerPath = await store.EnsureAsync(Core.Models.ModelCatalog.MeaningTokenizer, null, _stop.Token).ConfigureAwait(false);
                            _embedder = new SentenceEmbedder(modelPath, tokenizerPath);
                        }

                        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
                        var search = new MeaningSearch(new MeaningIndexStore(db), new MeetingRecall(db), _embedder);
                        if (Settings.Schedule.DeferOnBattery && !PowerStatus.Read().OnAc)
                        {
                            MeaningStatus = $"on · {search.Indexed:N0} pieces · new ones wait for the charger";
                        }
                        else
                        {
                            var (indexed, waiting) = await Task.Run(() => search.IndexPending(DateTimeOffset.UtcNow, 200, _stop.Token)).ConfigureAwait(false);
                            MeaningStatus = waiting > 0 ? $"indexing · {search.Indexed:N0} done, {waiting:N0} to go" : $"on · {search.Indexed:N0} pieces";
                            if (waiting > 0)
                            {
                                delay = TimeSpan.FromSeconds(5);   // catch up in small steps
                            }
                            else if (indexed > 0)
                            {
                                AppLog.Info($"meaning index: {indexed} piece(s) added");
                            }
                        }
                    }
                }
                catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or SqliteException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
                {
                    MeaningStatus = "not available: " + e.Message;
                    AppLog.Error("meaning search", e);
                    delay = TimeSpan.FromMinutes(10);
                }

                await Task.Delay(delay, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Translate one conversation's transcript (for reading; the stored transcript is not changed).</summary>
    public async Task<TranslatedTranscript> TranslateAsync(long conversationId, string language)
    {
        if (!CanMakeNotes)
        {
            throw new InvalidOperationException("Translation needs a notes model (Settings › Notes). In Claude Code, ask it to translate the transcript instead.");
        }

        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        using var model = CreateModel();
        return await new TranscriptTranslator(new ConversationStore(db, Settings.Conversations), Metered(model))
            .TranslateAsync(conversationId, language, _stop.Token).ConfigureAwait(false);
    }

    /// <summary>The stored transcript of one conversation, as "[HH:mm:ss Name (me|call)] text" lines.</summary>
    public string Transcript(long conversationId)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        return new ConversationStore(db, Settings.Conversations).Transcript(conversationId);
    }

    /// <summary>Draft a recap email of the latest conversation today (for the user to review and send).</summary>
    public async Task<RecapDraft?> DraftRecapAsync(long? conversationId = null)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var conversations = new ConversationStore(db, Settings.Conversations);
        var today = conversations.ListConversations(DateOnly.FromDateTime(DateTime.Now));
        var id = conversationId ?? (today.Count > 0 ? today[^1].Id : null);
        if (id is null || !CanMakeNotes)
        {
            return null;
        }

        using var model = CreateModel();
        return await new MeetingAssistant(conversations, new NotesStore(db), Metered(model)).DraftRecapAsync(id.Value, _stop.Token).ConfigureAwait(false);
    }

    /// <summary>Everything about one meeting, for the meeting view.</summary>
    public MeetingView? Meeting(long conversationId)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var conversations = new ConversationStore(db, Settings.Conversations);
        if (conversations.GetConversation(conversationId) is not { } c)
        {
            return null;
        }

        var notes = new NotesStore(db);
        return new MeetingView(c, conversations.Lines(conversationId),
            notes.ListNotes(c.LocalDay).Where(n => n.ConversationId == conversationId).ToList(),
            notes.ListTodos(null).Where(t => t.ConversationId == conversationId).ToList(),
            notes.PeopleIn(conversationId));
    }

    /// <summary>Minutes of meeting for one conversation (to save as Word or Markdown, or copy).</summary>
    public Minutes? MinutesFor(long conversationId, bool withTranscript)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var conversations = new ConversationStore(db, Settings.Conversations);
        if (conversations.GetConversation(conversationId) is not { } c)
        {
            return null;
        }

        var notes = new NotesStore(db);
        return MeetingMinutes.Build(c, conversations.Points(conversationId),
            notes.ListNotes(c.LocalDay).Where(n => n.ConversationId == conversationId),
            notes.ListTodos(null).Where(t => t.ConversationId == conversationId),
            notes.PeopleIn(conversationId), withTranscript ? conversations.Lines(conversationId) : null, Settings.Notes.MyName,
            highlights: conversations.Highlights(conversationId));
    }

    /// <summary>Conversations between two days, newest first, for the Meetings list.</summary>
    public IReadOnlyList<Conversation> Meetings(DateOnly from, DateOnly to)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        return new ConversationStore(db, Settings.Conversations).ListConversations(from, to).OrderByDescending(c => c.StartedAt).ToList();
    }

    /// <summary>The conversation of a search hit ("segment", "note" or "todo"), or null.</summary>
    public long? ConversationOf(string kind, long id)
    {
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        return new ConversationStore(db, Settings.Conversations).ConversationOf(kind, id);
    }

    /// <summary>Make notes for finished conversations with the configured model.</summary>
    public async Task<string> MakeNotesAsync()
    {
        if (!CanMakeNotes)
        {
            return "No note-making model is set. In Claude Code, run the svarasaar-process skill, or set a model in Settings.";
        }

        var summary = await MakePendingNotesAsync().ConfigureAwait(false);
        return $"{summary.Processed.Count} conversation(s) processed, {summary.Failed.Count} failed.";
    }

    /// <summary>Notes for every finished conversation that has none yet (or whose last try failed).</summary>
    private async Task<ProcessSummary> MakePendingNotesAsync()
    {
        using var model = CreateModel();
        using var db = SvaraSaarDatabase.Open(Paths.DatabasePath, DbKey);
        var conversations = new ConversationStore(db, Settings.Conversations);
        conversations.CloseIdle(DateTimeOffset.UtcNow);
        var summary = await new NotesProcessor(conversations, new NotesStore(db), Settings, Metered(model)).ProcessPendingAsync(null, _stop.Token).ConfigureAwait(false);
        Raise();
        return summary;
    }

    /// <summary>Save settings. Listening settings apply on the next start of the app.</summary>
    public void SaveSettings(SvaraSaarSettings settings)
    {
        SettingsFile.Save(Paths.SettingsPath, settings);
        Settings = settings;
        WakeBuiltIn();
        Raise();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_session is not null)
        {
            await _session.DisposeAsync().ConfigureAwait(false);
        }

        if (_workerLoop is not null)
        {
            await _workerLoop.ConfigureAwait(false);
        }

        _worker?.Dispose();
        _engines?.Dispose();
        _embedder?.Dispose();
        _pipelineDb?.Dispose();
        UiDb.Dispose();
        Events.Dispose();
        _stop.Dispose();
    }

    private bool _disposed;

    private static string Describe(SessionStatus s) =>
        s.Listening ? $"Listening to {(s.Meeting is { } m ? m.AppName : "your PC")}" : char.ToUpperInvariant(s.Reason[0]) + s.Reason[1..];

    private void Report(string text)
    {
        StatusText = text;
        Raise();
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>The Start notes shortcut to mention in the "take notes?" prompts, or null when shortcuts are off.</summary>
    public string? StartNotesShortcut => Settings.Hotkeys.Enabled && Settings.Hotkeys.StartNotes.Trim().Length > 0 ? Settings.Hotkeys.StartNotes.Trim() : null;

    /// <summary>A page changed data directly (a voice was named): pages, the bar and the tray refresh.</summary>
    public void NotifyChanged() => Raise();
}

/// <summary>A model download in progress, for the welcome page's progress bar.</summary>
public sealed record ModelDownloadState(string Purpose, string FileName, long Bytes, long Total)
{
    public double Percent => Total > 0 ? Math.Min(100, Bytes * 100.0 / Total) : 0;
}

/// <summary>Stores on the UI connection, for pages.</summary>
public sealed record UiStores(ConversationStore Conversations, NotesStore Notes, SpeakerStore Speakers);

/// <summary>One meeting for the meeting view: the conversation, every line, its notes, its to-dos, and who was there.</summary>
public sealed record MeetingView(Conversation Conversation, IReadOnlyList<TranscriptLine> Lines, IReadOnlyList<Note> Notes, IReadOnlyList<Todo> Todos, IReadOnlyList<string> People);

/// <summary>Opens the Meetings page on one conversation, optionally scrolled to and highlighting a line.</summary>
public sealed record MeetingLink(long ConversationId, long? LineId = null);
