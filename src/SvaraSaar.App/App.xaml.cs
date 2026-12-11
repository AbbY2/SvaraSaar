using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace SvaraSaar.App;

/// <summary>
/// Starts the host, the main window, the tray icon and the meeting bar. Closing the main window only hides
/// it: SvaraSaar keeps listening for calls from the tray until "Quit SvaraSaar".
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The app lives as long as the process; QuitAsync disposes the tray icon.")]
public partial class App : Application
{
    private MainWindow? _window;
    private MeetingBar? _bar;
    private TrayIcon? _tray;
    private CallNotifications? _calls;
    private bool _quitting;
    private bool _toldAboutTray;

    public App()
    {
        InitializeComponent();
    }

    /// <summary>The running app: database, settings and the listening pipeline. Null if start-up failed.</summary>
    public static AppHost? Host { get; private set; }

    /// <summary>Why the app could not open its data (shown in the window instead of crashing).</summary>
    public static string? StartupError { get; private set; }

    public static App CurrentApp => (App)Current;

    private static DispatcherQueue? _uiQueue;

    /// <summary>A second copy of SvaraSaar was started: show this copy's window instead (any thread).</summary>
    /// <summary>Another launch was handed to this copy: show the window, or the quick add box for "--quick-add".</summary>
    public static void OnRedirectedActivation(bool quickAdd = false) => _uiQueue?.Enqueue("redirected activation", () =>
    {
        if (quickAdd)
        {
            CurrentApp.ShowQuickAdd();
        }
        else
        {
            CurrentApp.ShowMainWindow();
        }
    });

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _uiQueue = DispatcherQueue.GetForCurrentThread();
        // Log, then keep running: SvaraSaar waits for calls in the tray, and vanishing silently loses the next meeting.
        UnhandledException += (_, e) =>
        {
            Core.AppLog.Error("unhandled UI exception (kept running)", e.Exception);
            e.Handled = e.Exception is not OutOfMemoryException;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Core.AppLog.Error("unhandled exception", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => Core.AppLog.Error("unobserved task exception", e.Exception);
        // Every orderly end of the process (quit, restart, Windows signing out or shutting down) leaves this line.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Core.AppLog.Info($"process exiting (exit code {Environment.ExitCode})");
        try
        {
            Host = new AppHost();
        }
#pragma warning disable CA1031 // Show any start-up failure in the window instead of crashing.
        catch (Exception e)
#pragma warning restore CA1031
        {
            StartupError = e.Message;
            Core.AppLog.Error("could not open data", e);
        }

        Look.Apply(Host?.Settings.Appearance.Look ?? Core.Settings.LookStyle.Glass);

        // Started at login (or restarted by Windows after a crash): stay in the tray, no window.
        var background = AppStartup.StartedInBackground();
        Core.AppLog.Info(Environment.GetCommandLineArgs().Contains(Pipeline.LoginStartup.BackgroundArgument)
            ? "started by Windows at sign-in"
            : background ? "started in the background (restart after a crash, or the package's startup task)" : "started by hand");
        AppStartup.RepairSignInStart();
        Pipeline.CrashRestart.Register();
        if (Host is { } host)
        {
            Lock = new AppLock(() => (host.Settings.Privacy.HelloLock && host.Settings.Appearance.WelcomeDone, host.Settings.Privacy.LockAfterMinutes))
            {
                TurnOff = why =>
                {
                    host.SaveSettings(host.Settings with { Privacy = host.Settings.Privacy with { HelloLock = false } });
                    host.Events.Log("hello_lock_off", "Windows Hello no longer available");
                    Core.AppLog.Info("hello lock turned off: " + why);
                },
            };
        }

        _window = new MainWindow();
        _window.AppWindow.Closing += (sender, e) =>
        {
            if (_quitting || Host is null)
            {
                return;
            }

            e.Cancel = true;            // keep running in the tray
            sender.Hide();
            if (!_toldAboutTray)
            {
                _toldAboutTray = true;
                _tray?.Notify("SvaraSaar is still running", "It keeps waiting for calls. Right-click the tray icon to pause or quit.");
            }
        };
        var quickAddOnly = Program.QuickAddAtStart && Host?.Settings.Appearance.WelcomeDone == true;
        if ((!background && !quickAddOnly) || Host is null || !Host.Settings.Appearance.WelcomeDone)   // the welcome always needs a window
        {
            _window.Activate();
        }

        if (Host is not null)
        {
            var ui = DispatcherQueue.GetForCurrentThread();
            _bar = new MeetingBar();
            _tray = new TrayIcon(ShowMainWindow, () => _bar.ShowAgain(), LockNow, ShowQuickAdd, () => _ = QuitAsync());
            Host.Changed += (_, _) => ui.Enqueue("meeting bar", _bar.Update);
            // Call notices with Start notes / Not this meeting buttons; the tray balloon when those are not available.
            _calls = new CallNotifications(ui, Host, ShowMainWindow);
            Host.CallNotice = notice => ui.Enqueue("call notification", () =>
            {
                if (!_calls.Show(notice, Lock?.Locked == true))
                {
                    var (title, message) = notice.Text(TimeZoneInfo.Local, Host.StartNotesShortcut);
                    _tray?.Notify(title, Lock?.Locked == true ? "Unlock SvaraSaar to see it." : message);
                }
            });
            Host.Changed += (_, _) => ui.Enqueue("call notification", () => _calls.Sync(Host.Session));
            Host.NotesReadyNotice = (id, title, message) => ui.Enqueue("notes ready", () =>
            {
                if (!_calls.ShowNotesReady(id, title, message, Lock?.Locked == true))
                {
                    _tray?.Notify(title, Lock?.Locked == true ? "Unlock SvaraSaar to see it." : message);
                }
            });
            _calls.HandleLaunchClick();     // started by Windows for a notification click: act on that click
            Lock!.Changed += (_, _) => ui.Enqueue("meeting bar", _bar.Update);
            // While locked, a notification says only what kind of thing happened, never meeting text.
            Host.Notify = (title, message) => ui.Enqueue("notification", () => _tray?.Notify(title,
                Lock.Locked ? "Unlock SvaraSaar to see it." : message.Length > 250 ? message[..250] + "…" : message));
            SetUpDictation();
            SetUpHotkeys();
            _ = Task.Run(Host.StartAsync);
            if (quickAddOnly)
            {
                ShowQuickAdd();     // started with --quick-add: just the box, the app stays in the tray
            }
        }
    }

    public void FinishWelcome() => _window?.ShowApp();

    /// <summary>Go to a page of the main window, for example Meetings with a <see cref="MeetingLink"/>.</summary>
    public void OpenPage(string tag, object? parameter = null) => _window?.Open(tag, parameter);

    /// <summary>The main window's handle, for file pickers in this unpackaged app.</summary>
    public nint MainWindowHandle => _window is null ? 0 : WinRT.Interop.WindowNative.GetWindowHandle(_window);

    private QuickAddWindow? _quickAdd;

    /// <summary>Quick add (shortcut or tray): one line becomes a to-do, with its day, time, person and priority read from it.</summary>
    public void ShowQuickAdd()
    {
        if (Host is not { } host)
        {
            return;
        }

        if (_quickAdd is null)
        {
            _quickAdd = new QuickAddWindow();
            _quickAdd.Add = parsed =>
            {
                var projects = host.Settings.Notes.Projects;
                var project = projects.Count > 0 ? projects[0] : "Other";
                var todo = host.AddTodoByHand(new NewTodo(parsed.Title, "", parsed.Owner, parsed.Due, parsed.Priority, project, parsed.RemindAt));
                var what = parsed.Describe();
                _tray?.Notify($"Added T{todo.Id}", Lock?.Locked == true ? "Unlock SvaraSaar to see it." :
                    todo.Title + (what.StartsWith("no date", StringComparison.Ordinal) ? "" : $" ({what})"));
            };
        }

        _quickAdd.ShowAndFocus();
    }

    /// <summary>Shortcuts that work in any app: pause, private mode, mark this moment, quick add (each confirmed in the tray).</summary>
    private void SetUpHotkeys()
    {
        var host = Host!;
        Hotkeys.OnPause = async () =>
        {
            var on = !host.ManualPause;
            await host.SetManualPauseAsync(on).ConfigureAwait(true);
            _tray?.Notify(on ? "SvaraSaar paused" : "SvaraSaar listening again", on ? "Nothing is heard until you press the shortcut again." : "Notes continue in calls.");
        };
        Hotkeys.OnPrivate = async () =>
        {
            var on = !host.PrivateMode;
            await host.SetPrivateAsync(on).ConfigureAwait(true);
            _tray?.Notify(on ? "Private mode on" : "Private mode off", on ? "Nothing is heard or kept." : "SvaraSaar listens in calls again.");
        };
        Hotkeys.OnQuickAdd = ShowQuickAdd;
        Hotkeys.OnStartNotes = async () =>
        {
            var (title, message, start) = Pipeline.StartNotesKey.Outcome(host.Session);
            if (start)
            {
                await host.ConfirmConsentAsync().ConfigureAwait(true);
                host.Events.Log("consent_from_shortcut", host.Session?.Meeting?.AppName);
            }

            _tray?.Notify(title, message);
        };
        Hotkeys.OnMark = () =>
        {
            if (host.Session?.Listening == true)
            {
                host.MarkMoment();
                _tray?.Notify("Moment marked", "It is listed in today's hand-off with what was just said.");
            }
            else
            {
                _tray?.Notify("Nothing to mark", "No call is being noted right now.");
            }
        };
        ReloadHotkeys();
    }

    /// <summary>Register the shortcuts from the current settings (after Settings saves them).</summary>
    public void ReloadHotkeys()
    {
        if (_window is not null && Host is not null)
        {
            var d = Host.Settings.Dictation;
            Hotkeys.Apply(WinRT.Interop.WindowNative.GetWindowHandle(_window), Host.Settings.Hotkeys, d.Enabled ? d.Toggle : "");
            DictationKeyStatus = DictationKeys.Apply(d.Enabled ? d.HoldKey : "", DispatcherQueue.GetForCurrentThread())
                ? null
                : $"\"{d.HoldKey}\" is not a hold key. Use RightCtrl, RightAlt, RightShift, ScrollLock or Pause.";
        }
    }

    /// <summary>Why the dictation hold key is not active, for Settings.</summary>
    public string? DictationKeyStatus { get; private set; }

    // ------------------------------------------------------------------ dictation

    private DictationPill? _pill;
    private bool _dictationBusy;

    private void SetUpDictation()
    {
        _pill = new DictationPill();
        _pill.Tick = () =>
        {
            var host = Host!;
            _pill.Update(host.DictationSeconds, host.DictationLevel);
            if (host.DictationFull)
            {
                _ = StopDictationAsync();      // longest dictation reached: type what we have
            }
        };
        DictationKeys.OnStart = () => _ = StartDictationAsync("Speak, then let go of the key");
        DictationKeys.OnStop = () => _ = StopDictationAsync();
        DictationKeys.OnCancel = () => _ = CancelDictationAsync();
        Hotkeys.OnDictate = () => _ = Host!.Dictating ? StopDictationAsync() : StartDictationAsync($"Speak, then press {Host.Settings.Dictation.Toggle} again");
    }

    private async Task StartDictationAsync(string hint)
    {
        if (_dictationBusy || Host is null)
        {
            return;
        }

        _pill!.ShowListening(hint);
        if (await Host.StartDictationAsync().ConfigureAwait(true) is { } problem)
        {
            _pill.ShowMessage("Dictation is not available", problem, "");
        }
    }

    private async Task CancelDictationAsync()
    {
        await Host!.CancelDictationAsync().ConfigureAwait(true);
        _pill?.Hide();
    }

    /// <summary>Stop listening, transcribe, and type the words where the cursor is.</summary>
    private async Task StopDictationAsync()
    {
        if (_dictationBusy || Host is null || !Host.Dictating)
        {
            return;
        }

        _dictationBusy = true;
        _pill!.ShowWorking();
        try
        {
            var result = await Host.StopDictationAsync().ConfigureAwait(true);
            if (result is null || result.Text.Length == 0)
            {
                _pill.ShowMessage("Didn't catch that", "No speech was heard. Hold the key a little longer.", "");
                return;
            }

            if (await TextTyper.TypeAsync(result.Text).ConfigureAwait(true))
            {
                _pill.ShowMessage($"Typed {result.Words} word{(result.Words == 1 ? "" : "s")}", Short(result.Text));
            }
            else
            {
                // Some windows (an admin app, the lock screen) refuse typed input: leave it on the clipboard instead.
                var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                package.SetText(result.Text);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                _pill.ShowMessage("Copied: press Ctrl+V", "This window did not accept typing.", "");
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Core.AppLog.Error("dictation failed", e);
            _pill.ShowMessage("Dictation failed", e.Message, "");
        }
        finally
        {
            _dictationBusy = false;
        }
    }

    private static string Short(string text) => text.Length > 60 ? text[..57] + "…" : text;

    /// <summary>Switch between the Glass and Standard looks right away.</summary>
    public void ChangeLook(Core.Settings.LookStyle style)
    {
        Look.Apply(style);
        _window?.ReloadLook();
        _bar?.ReloadLook();
        _pill?.ReloadLook();
        _quickAdd?.ReloadLook();
    }

    /// <summary>The Windows Hello lock (null when the data could not be opened).</summary>
    public AppLock? Lock { get; private set; }

    public void ShowMainWindow()
    {
        _window?.AppWindow.Show();
        _window?.Activate();
        if (Lock?.Locked == true && _window is not null)
        {
            _ = _window.PromptUnlockAsync();
        }
    }

    /// <summary>Tray → Lock: hide the meetings now (or say how to turn the lock on).</summary>
    private void LockNow()
    {
        if (Lock is { Enabled: true } appLock)
        {
            appLock.Lock();
            _window?.AppWindow.Hide();
            _tray?.Notify("SvaraSaar is locked", "Listening carries on. Open SvaraSaar and use Windows Hello to see your meetings.");
        }
        else
        {
            _tray?.Notify("Lock is off", "Turn on \"Lock with Windows Hello\" in Settings › Privacy first.");
            ShowMainWindow();
            OpenPage("Settings");
        }
    }

    /// <summary>Stop listening, close everything and exit.</summary>
    public async Task QuitAsync(string why = "Quit in the tray menu")
    {
        // Logged, so a SvaraSaar that is not running can be told apart: quit by the user, restarted, or ended (no line).
        Core.AppLog.Info("quitting: " + why);
        _quitting = true;
        Hotkeys.Clear();
        DictationKeys.Remove();
        _pill?.Close();
        _quickAdd?.Close();
        if (Host is not null)
        {
            await Host.DisposeAsync().ConfigureAwait(true);
        }

        _tray?.Dispose();
        _calls?.Dispose();
        Lock?.Dispose();
        _bar?.Close();
        _window?.Close();
        Exit();
    }

    /// <summary>"Update now": start the checked installer, then quit so it can replace the files. It starts the new version.</summary>
    public async Task InstallUpdateAsync(string setupPath)
    {
        if (_quitting)
        {
            return;     // already updating (two pages finished the same download) or closing
        }

        Host!.StartInstaller(setupPath);
        await QuitAsync("Updating with " + Path.GetFileName(setupPath)).ConfigureAwait(true);
    }

    /// <summary>After "delete all data" or choosing a backup to restore: start a fresh copy of SvaraSaar, then exit this one.
    /// The new copy waits for this one to close before it starts.</summary>
    public async Task RestartAsync()
    {
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        start.ArgumentList.Add(Program.AfterArgument);
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        System.Diagnostics.Process.Start(start);
        await QuitAsync("restarting").ConfigureAwait(true);
    }
}
