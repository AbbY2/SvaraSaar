using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SvaraSaar.Core.Models;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.App.Pages;

public sealed partial class SettingsPage : HostPage
{
    private static readonly (string Label, string Code)[] Languages = WelcomePage.Languages;

    private static readonly (string Label, NotesEngine Engine)[] Engines =
    [
        ("Built in: a small model on this PC (no key, nothing leaves the PC)", NotesEngine.BuiltIn),
        ("Claude Code over MCP (no API key; run the svarasaar-process skill)", NotesEngine.Assistant),
        ("A model at an OpenAI-compatible endpoint (Foundry Local, Ollama, OpenAI, Groq)", NotesEngine.OpenAiCompatible),
    ];

    public SettingsPage()
    {
        InitializeComponent();
        LanguageBox.ItemsSource = Languages.Select(l => l.Label).ToList();
        Model.ItemsSource = ModelCatalog.Whisper.Select(m => $"{m.Id["whisper-".Length..]}: {m.Purpose["Speech to text: ".Length..]}").ToList();
        Engine.ItemsSource = Engines.Select(e => e.Label).ToList();
        BuiltInBox.ItemsSource = BuiltInModels.All.Select(m => m.Label).ToList();
        TemplateBox.ItemsSource = Ai.NoteTemplates.All.Select(t => t.Name).ToList();
        TaskTarget.ItemsSource = new[] { "Nowhere (off)", "GitHub Issues", "Jira", "Azure DevOps", "Microsoft To Do" };
        // The built-in model's download and start show live, without re-reading the rest of the form.
        EventHandler onChanged = (_, _) => DispatcherQueue.Enqueue("built-in notes status", ShowBuiltInStatus);
        Loaded += (_, _) =>
        {
            if (Host is not null)
            {
                Host.Changed += onChanged;
            }
        };
        Unloaded += (_, _) =>
        {
            if (Host is not null)
            {
                Host.Changed -= onChanged;
            }
        };
    }

    /// <summary>The "Where" box for the chosen tracker, from settings.</summary>
    private static string WhereText(TaskSyncSettings t) => t.Target switch
    {
        Core.Settings.TaskTarget.GitHub => t.GitHubRepo,
        Core.Settings.TaskTarget.Jira => $"{t.JiraSite} {t.JiraProject} {t.JiraEmail}".Trim(),
        Core.Settings.TaskTarget.AzureDevOps => $"{t.AdoOrganization} {t.AdoProject} {t.AdoDoneState}".Trim(),
        Core.Settings.TaskTarget.MicrosoftToDo => t.ToDoListId,
        _ => "",
    };

    private static TaskSyncSettings ParseWhere(TaskSyncSettings t, Core.Settings.TaskTarget target, string where)
    {
        var p = where.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string At(int i) => i < p.Length ? p[i] : "";
        return target switch
        {
            Core.Settings.TaskTarget.GitHub => t with { Target = target, GitHubRepo = At(0) },
            Core.Settings.TaskTarget.Jira => t with { Target = target, JiraSite = At(0), JiraProject = At(1), JiraEmail = At(2) },
            Core.Settings.TaskTarget.AzureDevOps => t with { Target = target, AdoOrganization = At(0), AdoProject = At(1), AdoDoneState = At(2).Length > 0 ? At(2) : "Done" },
            Core.Settings.TaskTarget.MicrosoftToDo => t with { Target = target, ToDoListId = At(0) },
            _ => t with { Target = Core.Settings.TaskTarget.None },
        };
    }

    protected override void Refresh()
    {
        var s = Host!.Settings;
        MyName.Text = s.Notes.MyName;
        Profile.Text = s.Notes.Profile;
        Projects.Text = string.Join(", ", s.Notes.Projects);
        MeetingAware.IsOn = s.Capture.MeetingAwareOnly;
        WorkHours.IsOn = s.Schedule.WorkHours.Enabled;
        WorkStart.Time = s.Schedule.WorkHours.Start.ToTimeSpan();
        WorkEnd.Time = s.Schedule.WorkHours.End.ToTimeSpan();
        Voices.IsOn = s.Speakers.Enabled;
        LanguageBox.SelectedIndex = Math.Max(0, Array.FindIndex(Languages, l => l.Code == s.Speech.Language));
        var model = s.Speech.LocalModel == "small" ? "small-q8_0" : s.Speech.LocalModel;
        Model.SelectedIndex = Math.Max(0, ModelCatalog.Whisper.ToList().FindIndex(m => m.Id == "whisper-" + model));
        Vocabulary.Text = s.Speech.Vocabulary;
        AcceleratorBox.SelectedIndex = s.Speech.Accelerator switch { "gpu" => 1, "cpu" => 2, _ => 0 };
        HardwareText.Text = Host.AcceleratorSummary();
        OfficeOnly.IsOn = s.Conversations.OfficeOnly;
        MeaningOn.IsOn = s.Notes.MeaningSearch;
        Engine.SelectedIndex = Array.FindIndex(Engines, e => e.Engine == s.Notes.Engine);
        BuiltInBox.SelectedIndex = Math.Max(0, BuiltInModels.All.ToList().FindIndex(m => m.Alias == s.Notes.BuiltInModel));
        ShowEngineCards();
        TemplateBox.SelectedIndex = Math.Max(0, Ai.NoteTemplates.All.ToList().FindIndex(t => t.Id == s.Notes.Template));
        Endpoint.Text = s.Notes.Endpoint?.ToString() ?? "";
        NotesModel.Text = s.Notes.Model;
        KeyName.Text = s.Notes.ApiKeyName ?? "";
        _loading = true;
        GlassLook.IsOn = s.Appearance.Look == LookStyle.Glass;
        _loading = false;
        _ = ShowStartupAsync();
        DeferOnBattery.IsOn = s.Schedule.DeferOnBattery;
        LowPriority.IsOn = s.Startup.LowPriority;
        UpdatesCard.Visibility = Show(AppHost.CanCheckForUpdates);
        UpdatesOn.IsOn = s.Updates.Check;
        ShowUpdateStatus();
        var secrets = new SecretStore(Host.Paths.SecretsPath);
        IcsUrl.PlaceholderText = secrets.Get(Integrations.CalendarSync.SecretName) is null ? "Not connected" : "Connected (leave empty to keep it)";
        BriefMinutes.Value = s.Calendar.BriefMinutesBefore;
        TaskTarget.SelectedIndex = (int)s.Tasks.Target;
        TaskWhere.Text = WhereText(s.Tasks);
        TaskToken.PlaceholderText = secrets.Get("tasks-token") is null ? "No token saved" : "Saved (leave empty to keep it)";
        Redact.IsOn = s.Privacy.RedactTranscripts;
        _loading = true;
        HelloLock.IsOn = s.Privacy.HelloLock;
        _loading = false;
        LockMinutes.Value = s.Privacy.LockAfterMinutes;
        _ = ShowHelloStatusAsync();
        KeepTranscript.Value = s.Privacy.KeepTranscriptDays;
        KeepNotes.Value = s.Privacy.KeepNotesDays;
        KeepTodos.Value = s.Privacy.KeepFinishedTodosDays;
        AskConsent.IsOn = s.Consent.AskEachMeeting;
        Notice.Text = s.Consent.Notice;
        if (Host.TeamPolicyInForce() is { } teamPolicy)
        {
            TeamRules.Message = teamPolicy.Describe() + " Whichever is stricter, yours or the team's, is used.";
            TeamRules.IsOpen = true;
        }

        DictationOn.IsOn = s.Dictation.Enabled;
        HoldKey.Text = s.Dictation.HoldKey;
        DictationToggle.Text = s.Dictation.Toggle;
        DictationLanguage.ItemsSource ??= DictationLanguages.Select(l => l.Label).ToList();
        DictationLanguage.SelectedIndex = Math.Max(0, Array.FindIndex(DictationLanguages, l => l.Code == s.Dictation.Language));
        RemoveFillers.IsChecked = s.Dictation.RemoveFillers;
        DictationStatus.Text = App.CurrentApp.DictationKeyStatus ?? "";
        HotkeysOn.IsOn = s.Hotkeys.Enabled;
        PauseKey.Text = s.Hotkeys.Pause;
        PrivateKey.Text = s.Hotkeys.PrivateMode;
        MarkKey.Text = s.Hotkeys.MarkMoment;
        QuickKey.Text = s.Hotkeys.QuickAdd;
        StartKey.Text = s.Hotkeys.StartNotes;
        HotkeyStatus.Text = string.Join("\n", Hotkeys.Status);
        DigestOn.IsOn = s.Commitments.WeeklyDigest;
        DigestDay.ItemsSource ??= WeekDays.Select(d => System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.GetDayName(d)).ToList();
        DigestDay.SelectedIndex = Array.IndexOf(WeekDays, s.Commitments.DigestDay);
        DigestHour.Value = s.Commitments.DigestHour;
        RemindersOn.IsOn = s.Reminders.Enabled;
        NameAlertOn.IsOn = s.Alerts.OnMyName;
        AlertWords.Text = s.Alerts.Words;
        MorningOn.IsOn = s.Reminders.MorningSummary;
        MorningAt.Time = s.Reminders.MorningAt.ToTimeSpan();
        AuditLog.Text = string.Join("\n", Host.Events.Recent(12).Select(ev =>
            $"{ev.At.ToLocalTime():dd MMM HH:mm}  {ev.Kind.Replace('_', ' ')}{(string.IsNullOrEmpty(ev.Detail) ? "" : " · " + ev.Detail)}"));
        if (AuditLog.Text.Length == 0)
        {
            AuditLog.Text = "None yet.";
        }

        BackupOn.IsOn = s.Backup.Automatic;
        BackupKeep.Value = s.Backup.Keep;
        BackupFolderBox.Text = s.Backup.Folder ?? "";
        ShowBackups();

        var p = Host.Paths;
        var mcp = Path.Combine(AppContext.BaseDirectory, "svarasaar-mcp.exe");
        DataInfo.Text =
            $"Data folder: {p.DataDir}\nEncrypted database: {p.DatabasePath}\nSettings file: {p.SettingsPath}\nModels: {p.ModelsDir}\n" +
            $"Error log (no transcript text): {Core.AppLog.FilePath}\n\n" +
            "Connect Claude Code (no API key needed):\n" +
            $"claude mcp add svarasaar -- \"{(File.Exists(mcp) ? mcp : "<path to svarasaar-mcp.exe>")}\"";
        _ = ShowMicAppsAsync();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var s = Host!.Settings;
        Uri? endpoint = null;
        if (Endpoint.Text.Trim().Length > 0 && !Uri.TryCreate(Endpoint.Text.Trim(), UriKind.Absolute, out endpoint))
        {
            Saved.Text = "The endpoint is not a valid URL.";
            return;
        }

        var model = ModelCatalog.Whisper[Math.Max(0, Model.SelectedIndex)].Id["whisper-".Length..];
        var updated = s with
        {
            Notes = s.Notes with
            {
                MyName = MyName.Text.Trim().Length > 0 ? MyName.Text.Trim() : "Me",
                Profile = Profile.Text.Trim(),
                Projects = Projects.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                Engine = Engines[Math.Max(0, Engine.SelectedIndex)].Engine,
                BuiltInModel = BuiltInModels.All[Math.Max(0, BuiltInBox.SelectedIndex)].Alias,
                Template = Ai.NoteTemplates.All[Math.Max(0, TemplateBox.SelectedIndex)].Id,
                Endpoint = endpoint,
                Model = NotesModel.Text.Trim(),
                ApiKeyName = KeyName.Text.Trim().Length > 0 ? KeyName.Text.Trim() : null,
                MeaningSearch = MeaningOn.IsOn,
            },
            Capture = s.Capture with { MeetingAwareOnly = MeetingAware.IsOn },
            Schedule = s.Schedule with
            {
                WorkHours = new TimeWindow(TimeOnly.FromTimeSpan(WorkStart.Time), TimeOnly.FromTimeSpan(WorkEnd.Time), WorkHours.IsOn),
                DeferOnBattery = DeferOnBattery.IsOn,
            },
            Startup = s.Startup with { StartAtLogin = StartAtLogin.IsOn, LowPriority = LowPriority.IsOn },
            Updates = s.Updates with { Check = UpdatesOn.IsOn, Asked = s.Updates.Asked || UpdatesOn.IsOn != s.Updates.Check },
            Speakers = s.Speakers with { Enabled = Voices.IsOn, MyName = MyName.Text.Trim().Length > 0 ? MyName.Text.Trim() : "Me" },
            Speech = s.Speech with
            {
                Language = Languages[Math.Max(0, LanguageBox.SelectedIndex)].Code,
                LocalModel = model,
                Vocabulary = Vocabulary.Text.Trim(),
                Accelerator = AcceleratorBox.SelectedIndex switch { 1 => "gpu", 2 => "cpu", _ => "auto" },
            },
            Conversations = s.Conversations with { OfficeOnly = OfficeOnly.IsOn },
            Calendar = s.Calendar with { BriefMinutesBefore = Days(BriefMinutes.Value) },
            Tasks = ParseWhere(s.Tasks, (Core.Settings.TaskTarget)Math.Max(0, TaskTarget.SelectedIndex), TaskWhere.Text),
            Privacy = s.Privacy with
            {
                RedactTranscripts = Redact.IsOn,
                LockAfterMinutes = double.IsNaN(LockMinutes.Value) ? 5 : (int)Math.Clamp(LockMinutes.Value, 1, 240),
                KeepTranscriptDays = Days(KeepTranscript.Value),
                KeepNotesDays = Days(KeepNotes.Value),
                KeepFinishedTodosDays = Days(KeepTodos.Value),
            },
            Consent = s.Consent with
            {
                AskEachMeeting = AskConsent.IsOn,
                Notice = Notice.Text.Trim().Length > 0 ? Notice.Text.Trim() : new ConsentSettings().Notice,
            },
            Dictation = s.Dictation with
            {
                Enabled = DictationOn.IsOn,
                HoldKey = HoldKey.Text.Trim(),
                Toggle = DictationToggle.Text.Trim(),
                Language = DictationLanguages[Math.Max(0, DictationLanguage.SelectedIndex)].Code,
                RemoveFillers = RemoveFillers.IsChecked == true,
            },
            Hotkeys = s.Hotkeys with { Enabled = HotkeysOn.IsOn, Pause = PauseKey.Text.Trim(), PrivateMode = PrivateKey.Text.Trim(), MarkMoment = MarkKey.Text.Trim(), QuickAdd = QuickKey.Text.Trim(), StartNotes = StartKey.Text.Trim() },
            Commitments = s.Commitments with
            {
                WeeklyDigest = DigestOn.IsOn,
                DigestDay = WeekDays[Math.Max(0, DigestDay.SelectedIndex)],
                DigestHour = double.IsNaN(DigestHour.Value) ? 9 : (int)Math.Clamp(DigestHour.Value, 0, 23),
            },
            Alerts = s.Alerts with { OnMyName = NameAlertOn.IsOn, Words = AlertWords.Text.Trim() },
            Reminders = s.Reminders with
            {
                Enabled = RemindersOn.IsOn,
                MorningSummary = MorningOn.IsOn,
                MorningAt = TimeOnly.FromTimeSpan(MorningAt.Time),
            },
            Backup = s.Backup with
            {
                Automatic = BackupOn.IsOn,
                Keep = double.IsNaN(BackupKeep.Value) ? 7 : (int)Math.Clamp(BackupKeep.Value, 1, 60),
                Folder = BackupFolderBox.Text.Trim().Length > 0 ? BackupFolderBox.Text.Trim() : null,
            },
        };
        if (updated.Backup.Folder is { } folder && !Path.IsPathFullyQualified(folder))
        {
            Saved.Text = "Not saved: the backup folder must be a full path, for example D:\\Backups\\SvaraSaar.";
            return;
        }

        if (BackupPassword.Password.Length > 0 || BackupPasswordAgain.Password.Length > 0)
        {
            if (BackupPassword.Password != BackupPasswordAgain.Password)
            {
                Saved.Text = "Not saved: the two backup passwords are different.";
                return;
            }

            if (BackupPassword.Password.Length < 8)
            {
                Saved.Text = "Not saved: use at least 8 characters for the backup password.";
                return;
            }

            Host.SetBackupPassword(BackupPassword.Password);
            Host.Events.Log("backup_password_set", "Settings");
            BackupPassword.Password = "";
            BackupPasswordAgain.Password = "";
        }
        if (!AskConsent.IsOn && s.Consent.AskEachMeeting)
        {
            Host.Events.Log("consent_prompt_turned_off", "Settings");
        }
        // Secrets the user typed go to the encrypted store, never to settings.json.
        var store = new SecretStore(Host.Paths.SecretsPath);
        if (IcsUrl.Password.Trim().Length > 0)
        {
            store.Set(Integrations.CalendarSync.SecretName, IcsUrl.Password.Trim());
            IcsUrl.Password = "";
        }

        if (ApiKey.Password.Trim().Length > 0)
        {
            var keyName = updated.Notes.ApiKeyName ?? "notes-api-key";
            store.Set(keyName, ApiKey.Password.Trim());
            ApiKey.Password = "";
            KeyName.Text = keyName;
            updated = updated with { Notes = updated.Notes with { ApiKeyName = keyName } };
        }

        if (TaskToken.Password.Trim().Length > 0)
        {
            store.Set("tasks-token", TaskToken.Password.Trim());
            TaskToken.Password = "";
        }

        Host.SaveSettings(updated);
        Saved.Text = "Saved. Listening and speech settings apply the next time SvaraSaar starts.";
        App.CurrentApp.ReloadHotkeys();
        HotkeyStatus.Text = string.Join("\n", Hotkeys.Status.Where(s => !s.Contains("dictation", StringComparison.Ordinal)));
        DictationStatus.Text = string.Join("\n", Hotkeys.Status.Where(s => s.Contains("dictation", StringComparison.Ordinal))
            .Append(App.CurrentApp.DictationKeyStatus ?? "").Where(s => s.Length > 0));
        if (Hotkeys.Status.Any(s => s.Contains("in use", StringComparison.Ordinal) || s.Contains("not a shortcut", StringComparison.Ordinal)))
        {
            Saved.Text += " One shortcut could not be set: see Shortcuts.";
        }

        _ = ApplyStartupAsync(StartAtLogin.IsOn);
    }

    // ------------------------------------------------------------------ new versions

    private void ShowUpdateStatus()
    {
        var host = Host!;
        var mine = $"You have {Core.Updates.Format(AppHost.CurrentVersion)}.";
        UpdateStatus.Text = host.Update is { } u ? $"{mine} SvaraSaar {u.Number} is ready: see Today."
            : host.UpdateError is { } error ? $"{mine} The last check failed: {error}"
            : host.UpdateCheckedAt is { } at && host.Settings.Updates.Skipped is { } skipped
                && Core.Updates.ParseVersion(skipped) is { } sv && sv > Core.Updates.ParseVersion(Core.Updates.Format(AppHost.CurrentVersion))
                ? $"{mine} You skipped {skipped}; a later version will be offered (checked {at:d MMM HH:mm})."
            : host.UpdateCheckedAt is { } at2 ? $"{mine} Up to date (checked {at2:d MMM HH:mm})."
            : mine;
    }

    private async void OnCheckUpdateNow(object sender, RoutedEventArgs e)
    {
        UpdateCheckNow.IsEnabled = false;
        UpdateStatus.Text = "Asking GitHub…";
        try
        {
            await Host!.CheckForUpdateAsync(force: true).ConfigureAwait(true);
            ShowUpdateStatus();
        }
        finally
        {
            UpdateCheckNow.IsEnabled = true;
        }
    }

    // ------------------------------------------------------------------ sound check

    private const int SoundCheckSeconds = 6;
    private string? _otherMicApp;

    private async Task ShowMicAppsAsync()
    {
        try
        {
            var (text, others) = await Task.Run(Host!.MicReport).ConfigureAwait(true);
            SoundCheckMics.Text = text;
            _otherMicApp = others.Count > 0 ? others[0] : null;
            SoundCheckAddApp.Content = _otherMicApp is { } app ? $"Treat {app} as a call app" : "";
            SoundCheckAddApp.Visibility = Show(_otherMicApp is not null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SoundCheckMics.Text = "Could not see which apps use the microphone: " + ex.Message;
        }
    }

    private async void OnSoundCheck(object sender, RoutedEventArgs e)
    {
        SoundCheckGo.IsEnabled = false;
        SoundCheckBusy.IsActive = true;
        SoundCheckVerdict.IsOpen = false;
        var left = SoundCheckSeconds;
        SoundCheckStatus.Text = $"Listening: speak now… {left}";
        var countdown = DispatcherQueue.CreateTimer();
        countdown.Interval = TimeSpan.FromSeconds(1);
        countdown.Tick += (_, _) => UiGuard.Run("sound check", () => SoundCheckStatus.Text = --left > 0 ? $"Listening: speak now… {left}" : "Writing it down…");
        countdown.Start();
        try
        {
            var (result, problem) = await Host!.SoundCheckAsync(SoundCheckSeconds, CancellationToken.None).ConfigureAwait(true);
            countdown.Stop();
            if (result is null)
            {
                SoundCheckStatus.Text = problem ?? "";
                return;
            }

            SoundCheckStatus.Text = Pipeline.SoundCheck.Summary(result);
            SoundCheckVerdict.Severity = result.Verdict switch
            {
                Pipeline.SoundVerdict.Good => InfoBarSeverity.Success,
                Pipeline.SoundVerdict.Silent => InfoBarSeverity.Error,
                _ => InfoBarSeverity.Warning,
            };
            SoundCheckVerdict.Title = result.Verdict switch
            {
                Pipeline.SoundVerdict.Good => "Heard you clearly",
                Pipeline.SoundVerdict.Silent => "No sound from the microphone",
                Pipeline.SoundVerdict.NoSpeech => "No speech heard",
                Pipeline.SoundVerdict.WrongLanguage => "Heard you, in another language",
                _ => "Heard you, but unsure",
            };
            SoundCheckVerdict.Message = Pipeline.SoundCheck.Advice(result, result.CallLanguage);
            SoundCheckHeard.Text = result.Text.Length > 0 ? $"“{result.Text}”" : "(nothing written down)";
            SoundCheckVerdict.IsOpen = true;
            await ShowMicAppsAsync().ConfigureAwait(true);
        }
        finally
        {
            countdown.Stop();
            SoundCheckBusy.IsActive = false;
            SoundCheckGo.IsEnabled = true;
        }
    }

    private async void OnAddCallApp(object sender, RoutedEventArgs e)
    {
        if (_otherMicApp is { } app)
        {
            Host!.AddCallApp(app);
            SoundCheckAddApp.Visibility = Visibility.Collapsed;
            Saved.Text = $"{app} is now a call app. It applies the next time SvaraSaar starts.";
            await ShowMicAppsAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Start at login: the package's StartupTask when installed, the per-user Run value otherwise.</summary>
    private async Task ApplyStartupAsync(bool on)
    {
        try
        {
            if (await AppStartup.SetAsync(on).ConfigureAwait(true) is { } problem)
            {
                Saved.Text += " " + problem;
                StartAtLogin.IsOn = await AppStartup.IsEnabledAsync().ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Saved.Text += " Could not change start at sign-in: " + ex.Message;
        }
    }

    private async Task ShowStartupAsync()
    {
        try
        {
            StartAtLogin.IsOn = await AppStartup.IsEnabledAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Core.AppLog.Error("startup task state", ex);
        }
    }

    private bool _loading;

    private static readonly (string Label, string Code)[] DictationLanguages = [("Same as my calls", ""), .. Languages];

    private static readonly DayOfWeek[] WeekDays =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    private static int Days(double value) => double.IsNaN(value) ? 0 : (int)Math.Clamp(value, 0, 3650);

    /// <summary>The look applies (and is saved) at once, so you can compare.</summary>
    private void OnLookToggled(object sender, RoutedEventArgs e)
    {
        if (_loading || Host is null)
        {
            return;
        }

        var style = GlassLook.IsOn ? LookStyle.Glass : LookStyle.Standard;
        Host.SaveSettings(Host.Settings with { Appearance = Host.Settings.Appearance with { Look = style } });
        App.CurrentApp.ChangeLook(style);
    }

    // ------------------------------------------------------------------ who makes notes

    private void OnEngineChanged(object sender, SelectionChangedEventArgs e) => ShowEngineCards();

    /// <summary>The built-in model card for the built-in engine; endpoint, model name and key for your own endpoint.</summary>
    private void ShowEngineCards()
    {
        var engine = Engines[Math.Max(0, Engine.SelectedIndex)].Engine;
        BuiltInCard.Visibility = Show(engine == NotesEngine.BuiltIn);
        EndpointCard.Visibility = ModelNameCard.Visibility = ApiKeyCard.Visibility = Show(engine == NotesEngine.OpenAiCompatible);
        ShowBuiltInStatus();
    }

    private void ShowBuiltInStatus()
    {
        if (Host is null)
        {
            return;
        }

        var status = Host.BuiltIn;
        BuiltInStatus.Text = Host.Settings.Notes.Engine == NotesEngine.BuiltIn
            ? status.Text
            : "Press Save to download and start it. Notes, recaps, Ask answers and translation then use it.";
        BuiltInProgress.Visibility = Show(status.Percent is not null && Host.Settings.Notes.Engine == NotesEngine.BuiltIn);
        BuiltInProgress.Value = status.Percent ?? 0;
    }

    private async Task ShowHelloStatusAsync()
    {
        var reason = await AppLock.UnavailableReasonAsync().ConfigureAwait(true);
        HelloLock.IsEnabled = reason is null || HelloLock.IsOn;      // can always be turned off
        HelloStatus.Text = reason ?? (HelloLock.IsOn
            ? "On. It locks when SvaraSaar starts, when you lock Windows, after the time above, or from the tray (Lock with Windows Hello). " +
              "Claude Code reads SvaraSaar through MCP on your own account and is not affected."
            : "Off. Anyone at this PC while you are signed in can open SvaraSaar.");
    }

    /// <summary>Turning the lock on asks Windows Hello once, so it is known to work; it applies (and is saved) at once.</summary>
    private async void OnHelloToggled(object sender, RoutedEventArgs e)
    {
        if (_loading || Host is null)
        {
            return;
        }

        var on = HelloLock.IsOn;
        if (on)
        {
            HelloLock.IsEnabled = false;
            string? why;
            try
            {
                why = await AppLock.UnavailableReasonAsync().ConfigureAwait(true)
                      ?? await AppLock.VerifyAsync(App.CurrentApp.MainWindowHandle, "Turn on the SvaraSaar lock").ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
                Core.AppLog.Error("windows hello", ex);
                why = "Windows Hello could not be reached: " + ex.Message;
            }
            finally
            {
                HelloLock.IsEnabled = true;
            }

            if (why is not null)
            {
                _loading = true;
                HelloLock.IsOn = false;
                _loading = false;
                await ShowHelloStatusAsync().ConfigureAwait(true);
                HelloStatus.Text = "Not turned on: " + why;
                return;
            }
        }

        Host.SaveSettings(Host.Settings with { Privacy = Host.Settings.Privacy with { HelloLock = on } });
        Host.Events.Log(on ? "hello_lock_on" : "hello_lock_off", "Settings");
        if (!on)
        {
            App.CurrentApp.Lock?.Release();
        }

        await ShowHelloStatusAsync().ConfigureAwait(true);
    }

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        DataMessage.Text = "Exporting…";
        try
        {
            var r = await Task.Run(Host!.ExportAll).ConfigureAwait(true);
            DataMessage.Text = $"Exported to {r.Path} ({r.Rows.Values.Sum()} rows, {r.Days} day page(s)).";
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{r.Path}\"");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            DataMessage.Text = "Export failed: " + ex.Message;
        }
    }

    private async void OnDeleteAll(object sender, RoutedEventArgs e)
    {
        var confirm = new TextBox { PlaceholderText = "Type DELETE" };
        var dialog = new ContentDialog
        {
            Title = "Delete all your SvaraSaar data?",
            Content = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = "This permanently deletes every transcript, note, to-do, topic, person and voice fingerprint, plus your settings " +
                               "and stored API keys. It cannot be undone. Downloaded models and export files are kept. " +
                               "Export first if you want a copy. SvaraSaar restarts empty." +
                               (Host!.ComplianceStatus().Enabled
                                   ? "\n\nCompliance mode is on: this also deletes the audit trail and its seal. Export it for your auditor first (Compliance page)."
                                   : ""),
                    },
                    confirm,
                },
            },
            PrimaryButtonText = "Delete everything",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        if (confirm.Text.Trim() != "DELETE")
        {
            DataMessage.Text = "Nothing deleted (type DELETE to confirm).";
            return;
        }

        DataMessage.Text = "Deleting…";
        await Host!.DeleteAllAsync().ConfigureAwait(true);
        await App.CurrentApp.RestartAsync().ConfigureAwait(true);
    }

    // ------------------------------------------------------------------ backups

    private void ShowBackups(string? message = null)
    {
        var host = Host!;
        BackupPasswordState.Text = host.HasBackupPassword
            ? "Set. New copies are locked with it and open on any PC with SvaraSaar (you need the password to restore). Forget it and those copies cannot be opened."
            : "Not set. Copies are locked with this PC's key and open only on this PC. Set one to restore on a new PC.";
        RemoveBackupPassword.IsEnabled = host.HasBackupPassword;
        var list = host.Backups();
        BackupList.ItemsSource = list.Select(BackupItem.From).ToList();
        var status = list.Count == 0
            ? $"No backups yet in {host.BackupFolder}."
            : $"{list.Count} backup(s) in {host.BackupFolder}. Newest: {list[0].At.ToLocalTime():ddd d MMM, HH:mm}.";
        BackupMessage.Text = string.Join("\n", new[] { message, host.BackupError, status }.Where(t => !string.IsNullOrEmpty(t)));
    }

    private async void OnBackupNow(object sender, RoutedEventArgs e)
    {
        BackupNowButton.IsEnabled = false;
        BackupMessage.Text = "Backing up…";
        try
        {
            var made = await Host!.BackupNowAsync().ConfigureAwait(true);
            ShowBackups($"Backed up: {made.Name} ({made.Bytes / 1024.0 / 1024:0.0} MB{(made.Portable ? ", locked with your backup password" : "")}).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or InvalidDataException)
        {
            ShowBackups("Backup failed: " + ex.Message);
        }
        finally
        {
            BackupNowButton.IsEnabled = true;
        }
    }

    private void OnOpenBackupFolder(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Host!.BackupFolder);
        System.Diagnostics.Process.Start("explorer.exe", $"\"{Host.BackupFolder}\"");
    }

    private async void OnChooseBackupFolder(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FolderPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.CurrentApp.MainWindowHandle);
        if (await picker.PickSingleFolderAsync() is { } folder)
        {
            BackupFolderBox.Text = folder.Path;
            Saved.Text = "Press Save to use this folder.";
        }
    }

    private void OnDefaultBackupFolder(object sender, RoutedEventArgs e)
    {
        BackupFolderBox.Text = "";
        Saved.Text = "Press Save to use the default backups folder.";
    }

    private async void OnRemoveBackupPassword(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "Remove the backup password?",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = "New copies will open only on this PC. Copies already made with the password still need it to restore, so keep it somewhere safe.",
            },
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            Host!.SetBackupPassword(null);
            Host.Events.Log("backup_password_removed", "Settings");
            ShowBackups("Backup password removed.");
        }
    }

    private async void OnRestore(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not BackupItem item)
        {
            return;
        }

        var password = new PasswordBox { PlaceholderText = "Backup password", Visibility = item.Backup.Portable ? Visibility.Visible : Visibility.Collapsed };
        var dialog = new ContentDialog
        {
            Title = $"Restore the backup from {item.When}?",
            Content = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = "SvaraSaar restarts and everything goes back to how it was then: transcripts, notes, to-dos and people " +
                               "from after that time are replaced. Your current database is kept next to it (svarasaar.db.before-restore-…), " +
                               "so you can go back. Settings and models are not changed." +
                               (item.Backup.Portable ? "\n\nThis copy is locked with a backup password:" : ""),
                    },
                    password,
                },
            },
            PrimaryButtonText = "Restore and restart",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            BackupMessage.Text = "Checking the backup…";
            var backup = item.Backup;
            var typed = password.Password;
            await Task.Run(() => Host!.ScheduleRestore(backup, typed)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        {
            ShowBackups("Not restored: " + ex.Message);
            return;
        }

        BackupMessage.Text = "Restarting to restore…";
        await App.CurrentApp.RestartAsync().ConfigureAwait(true);
    }
}

/// <summary>A backup in the Settings list.</summary>
public sealed record BackupItem(BackupInfo Backup, string When, string Meta)
{
    public static BackupItem From(BackupInfo b) => new(b,
        b.At.ToLocalTime().ToString("dddd d MMM yyyy, HH:mm", System.Globalization.CultureInfo.CurrentCulture),
        $"{b.Bytes / 1024.0 / 1024:0.0} MB · " + (b.Portable ? "locked with your backup password (opens on any PC)" : "locked with this PC's key"));

    public override string ToString() => $"Backup {When}, {Meta}";
}
