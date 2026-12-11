using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SvaraSaar.Core.Model;
using SvaraSaar.Core.Ports;

namespace SvaraSaar.App.Pages;

public sealed partial class TodayPage : HostPage
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _tick;

    public TodayPage()
    {
        InitializeComponent();
        // The level meter and status move on their own, so refresh every second while the page is open.
        _tick = DispatcherQueue.CreateTimer();
        _tick.Interval = TimeSpan.FromSeconds(1);
        _tick.Tick += (_, _) => UiGuard.Run("Today refresh", SafeRefresh);
        Loaded += (_, _) => _tick.Start();
        Unloaded += (_, _) => _tick.Stop();
    }

    protected override bool FollowsLiveChanges => true;

    // ------------------------------------------------------------------ ready for your calls?

    private static readonly TimeSpan ReadyCheckEvery = TimeSpan.FromMinutes(1);
    private DateTime _readyCheckedAt = DateTime.MinValue;
    private string _readyDismissed = "";       // the issues the user closed the bar on; it comes back when they change

    private async Task CheckReadinessAsync()
    {
        try
        {
            var host = Host!;
            var startsAtSignIn = await AppStartup.IsEnabledAsync().ConfigureAwait(true);
            var issues = await Task.Run(() => host.CheckReadiness(startsAtSignIn)).ConfigureAwait(true);
            var key = string.Join(",", issues.Select(i => i.Id));
            ReadyList.ItemsSource = issues.Select(ReadyItem.From).ToList();
            ReadyBar.Title = issues.Count == 1 ? "1 thing could make you miss a call" : $"{issues.Count} things could make you miss a call";
            ReadyBar.Severity = issues.Any(i => i.Serious) ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
            ReadyBar.IsOpen = issues.Count > 0 && key != _readyDismissed;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Core.AppLog.Error("readiness check failed", e);
        }
    }

    private void OnReadyClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton && ReadyList.ItemsSource is List<ReadyItem> shown)
        {
            _readyDismissed = string.Join(",", shown.Select(i => i.Issue.Id));
        }
    }

    private async void OnReadyFix(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: Core.ReadinessIssue issue } || Host is not { } host)
        {
            return;
        }

        try
        {
            switch (issue.Fix)
            {
                case Core.ReadinessFix.StartAtSignIn:
                    if (await AppStartup.SetAsync(true).ConfigureAwait(true) is { } problem)
                    {
                        await new ContentDialog { Title = "Could not turn on start at sign-in", Content = problem, CloseButtonText = "OK", XamlRoot = XamlRoot }.ShowAsync();
                    }
                    else
                    {
                        host.RememberStartAtSignIn();
                    }

                    break;
                case Core.ReadinessFix.DetectLanguage:
                    host.UseLanguageDetection();
                    var inCall = host.Session?.Meeting is not null;
                    var restart = await new ContentDialog
                    {
                        Title = "Calls will detect their language",
                        Content = inCall ? "It applies the next time SvaraSaar starts (not now: a call is on)." : "It applies when SvaraSaar starts again. Restart it now?",
                        PrimaryButtonText = inCall ? "" : "Restart now",
                        CloseButtonText = inCall ? "OK" : "Later",
                        DefaultButton = ContentDialogButton.Primary,
                        XamlRoot = XamlRoot,
                    }.ShowAsync();
                    if (restart == ContentDialogResult.Primary)
                    {
                        await App.CurrentApp.RestartAsync().ConfigureAwait(true);
                        return;
                    }

                    break;
                case Core.ReadinessFix.UseBuiltInNotes:
                    host.UseBuiltInNotes();
                    await new ContentDialog
                    {
                        Title = "SvaraSaar makes the notes now",
                        Content = "The built-in model downloads once (about 1.5 GB) and then works offline. Waiting calls get their notes " +
                                  "while no call is on (and on the charger, if SvaraSaar waits for it on battery); a \"Notes ready\" notification comes for each.",
                        CloseButtonText = "OK", XamlRoot = XamlRoot,
                    }.ShowAsync();
                    break;
                case Core.ReadinessFix.OpenMicPrivacy:
                    await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-microphone"));
                    break;
                case Core.ReadinessFix.OpenNotifications:
                    await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:notifications"));
                    break;
                case Core.ReadinessFix.OpenSettings:
                    App.CurrentApp.OpenPage("Settings");
                    return;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Core.AppLog.Error("readiness fix failed: " + issue.Id, ex);
        }

        _readyCheckedAt = DateTime.MinValue;       // check again on the next refresh
    }

    // ------------------------------------------------------------------ new version

    private static string? _updateClosed;     // what the user closed this run ("offer" or a version); it stays closed until the next start
    private static (string Title, string Message)? _updateNote;   // the last "Update now" outcome (wait for the call, failed), kept until the next click

    private void ShowUpdateBar(AppHost host)
    {
        UpdateProgress.Visibility = Visibility.Collapsed;
        UpdateMain.IsEnabled = true;
        UpdateBar.IsClosable = true;
        if (host.Update is { } update && host.UpdateDownload is { } download)
        {
            // Downloading (it carries on if the user leaves this page and comes back).
            UpdateBar.Title = $"Updating to SvaraSaar {update.Number}";
            UpdateBar.Message = $"Downloading the installer ({download.Text}), then checking it against the release's checksum. You can keep working.";
            UpdateProgress.Visibility = Visibility.Visible;
            UpdateProgress.IsIndeterminate = download.Fraction is null;
            UpdateProgress.Value = download.Fraction ?? 0;
            UpdateMain.Content = "Update now";
            UpdateMain.IsEnabled = false;
            UpdateOther.Content = "What's new";
            UpdateSkip.Visibility = Visibility.Collapsed;
            UpdateBar.IsClosable = false;
            UpdateBar.IsOpen = true;
        }
        else if (host.Update is { } ready)
        {
            (UpdateBar.Title, UpdateBar.Message) = _updateNote ?? ($"SvaraSaar {ready.Number} is ready",
                $"You have {Core.Updates.Format(AppHost.CurrentVersion)}. Your meetings, notes and settings are kept when you update.");
            UpdateMain.Content = host.CanInstallUpdate ? "Update now" : "Download";
            UpdateOther.Content = "What's new";
            UpdateSkip.Visibility = Visibility.Visible;
            UpdateBar.IsOpen = _updateClosed != ready.Number;
        }
        else if (host.ShouldOfferUpdateChecks)
        {
            UpdateBar.Title = "Tell you when a new version of SvaraSaar is out?";
            UpdateBar.Message = "Once a day SvaraSaar would ask GitHub for the latest version number. Nothing about you or your meetings is sent, and nothing is installed without you.";
            UpdateMain.Content = "Yes, tell me";
            UpdateOther.Content = "No thanks";
            UpdateSkip.Visibility = Visibility.Collapsed;
            UpdateBar.IsOpen = _updateClosed != "offer";
        }
        else
        {
            UpdateBar.IsOpen = false;
        }
    }

#pragma warning disable CA1822 // XAML event handlers must be instance methods
    private void OnUpdateClosed(InfoBar sender, InfoBarClosedEventArgs args)
#pragma warning restore CA1822
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
        {
            _updateClosed = Host?.Update?.Number ?? "offer";
        }
    }

    private async void OnUpdateMain(object sender, RoutedEventArgs e)
    {
        if (Host is not { } host)
        {
            return;
        }

        if (host.Update is { } update && host.CanInstallUpdate)
        {
            await UpdateNowAsync(host, update).ConfigureAwait(true);
            return;
        }

        if (host.Update is { } other)
        {
            // Zip users (and releases without a checked installer) pick their download on the release page.
            host.Events.Log("update_download", other.Number);
            await Windows.System.Launcher.LaunchUriAsync(other.PageUrl);
        }
        else
        {
            host.AnswerUpdateOffer(true);
        }

        Refresh();
    }

    /// <summary>Download and check the installer (progress shows on the bar), then install and restart. Waits out a live call.</summary>
    private async Task UpdateNowAsync(AppHost host, Core.AvailableUpdate update)
    {
        _updateNote = null;
        if (host.UpdateBlockedReason is { } wait)
        {
            _updateNote = ($"SvaraSaar {update.Number} is ready", wait);
            ShowUpdateBar(host);
            return;
        }

        try
        {
            var download = host.DownloadUpdateAsync();
            ShowUpdateBar(host);
            var setup = await download.ConfigureAwait(true);
            if (host.UpdateBlockedReason is { } started)
            {
                _updateNote = ($"SvaraSaar {update.Number} is ready", started + " The installer is downloaded and checked; press Update now again afterwards.");
                return;
            }

            UpdateBar.Title = $"Updating to SvaraSaar {update.Number}";
            UpdateBar.Message = "Checked. SvaraSaar closes now, installs the update and opens again in about a minute.";
            await App.CurrentApp.InstallUpdateAsync(setup).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException
                                       or TaskCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Core.AppLog.Error("update failed", ex);
            _updateNote = ("The update did not finish", (ex is TaskCanceledException ? "The download took too long." : ex.Message) +
                " Nothing was changed. Try again, or use What's new to download it yourself.");
        }
        finally
        {
            if (XamlRoot is not null)
            {
                ShowUpdateBar(host);
            }
        }
    }

    private async void OnUpdateOther(object sender, RoutedEventArgs e)
    {
        if (Host is not { } host)
        {
            return;
        }

        if (host.Update is { } update)
        {
            await Windows.System.Launcher.LaunchUriAsync(update.PageUrl);
        }
        else
        {
            host.AnswerUpdateOffer(false);
            Refresh();
        }
    }

    private void OnUpdateSkip(object sender, RoutedEventArgs e)
    {
        if (Host?.Update is { } update)
        {
            _updateNote = null;
            Host.SkipUpdate(update);
            Refresh();
        }
    }

    protected override void Refresh()
    {
        var host = Host!;
        var listening = host.Session?.Listening == true;
        var now = DateTime.Now;
        var name = host.Settings.Notes.MyName is { Length: > 0 } n && !n.Equals("me", StringComparison.OrdinalIgnoreCase) ? ", " + n.Split(' ')[0] : "";
        Greeting.Text = (now.Hour < 12 ? "Good morning" : now.Hour < 17 ? "Good afternoon" : "Good evening") + name;
        StateText.Text = host.StatusText;
        StateDot.Fill = listening ? (Brush)Application.Current.Resources["SvLiveBrush"]
            : host.Session?.NeedsConsent == true || host.StartError is not null ? (Brush)Application.Current.Resources["SvWaitBrush"]
            : new SolidColorBrush(Colors.Gray);
        LivePill.Visibility = Show(listening);
        var devices = host.Captures.Select(c =>
            $"{(c.Source == AudioSourceKind.Me ? "Mic" : "Call")}: {c.DeviceName ?? "?"}{(c.State == CaptureState.Error ? " (error: " + c.Error + ")" : "")}" +
            (c.EchoCancellationActive ? " · echo cancellation on" : "") +
            (c.State == CaptureState.Listening ? $" · level {c.Level * 100:0}% · {c.BuffersReceived} buffers" : ""));
        DeviceText.Text = string.Join("   ", devices) + (host.EchoCancelling ? "   · built-in echo cancellation on" : "") +
            (AppHost.SpeechRuntime == "not loaded yet" ? "" : $"   · speech-to-text on {AppHost.SpeechRuntime}") +
            (host.QueueLength > 0 ? $"   {host.QueueLength} clip(s) waiting for speech-to-text" + (host.TranscriptionHeld is { } why ? $" ({why})" : "") : "");
        if (DateTime.UtcNow - _readyCheckedAt > ReadyCheckEvery)
        {
            _readyCheckedAt = DateTime.UtcNow;
            _ = CheckReadinessAsync();
        }

        ShowUpdateBar(host);
        ConsentBar.IsOpen = host.Session?.NeedsConsent == true;
        if (ConsentBar.IsOpen)
        {
            ConsentBar.Title = $"A {host.Session!.Meeting?.AppName} call started. Take notes?";
        }

        BriefText.Text = host.NextBrief ?? "";
        BriefHeader.Visibility = BriefText.Visibility = Show(host.NextBrief is not null);
        PauseButton.IsChecked = host.ManualPause;
        PrivateButton.IsChecked = host.PrivateMode;
        NotesButton.Visibility = Show(host.CanMakeNotes);

        // Only when a line was added: replacing the list every second jumped the scroll and closed a line's menu.
        var lines = host.Ui.Conversations.LatestLines(40).Select(LineItem.From).ToList();
        var changed = Lines.ItemsSource is not List<LineItem> shown || !shown.SequenceEqual(lines);
        ShowItems(Lines, lines);
        NoLines.Visibility = Show(lines.Count == 0);
        if (changed && lines.Count > 0)
        {
            Lines.ScrollIntoView(lines[^1]);
        }

        var open = host.Ui.Notes.ListTodos(TodoStatus.Open);
        var mine = open.Where(t => t.IsMine).Select(TodoItem.From).ToList();
        TodoHeader.Text = $"My to-dos ({mine.Count} open)";
        ShowItems(Todos, mine);
        var today = host.Ui.Conversations.ListConversations(DateOnly.FromDateTime(now)).Select(ConversationItem.From).ToList();
        ShowItems(Conversations, today);
        StatMine.Text = mine.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
        StatWaiting.Text = open.Count(t => !t.IsMine).ToString(System.Globalization.CultureInfo.CurrentCulture);
        StatMeetings.Text = today.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
        DateLine.Text = now.ToString("dddd, d MMMM", System.Globalization.CultureInfo.CurrentCulture) +
            (today.Count == 0 ? " · no conversations yet" : $" · {today.Count} conversation{(today.Count == 1 ? "" : "s")} so far");
    }

    // ------------------------------------------------------------------ transcript and translation

    /// <summary>Ticked: the to-do is done (it leaves the list; the Board's Done column keeps it).</summary>
    private void OnTodoDone(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is TodoItem item)
        {
            Host!.SetTodoDone(item.Id, done: true);
            SafeRefresh();
        }
    }

    private async void OnEditTodo(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is TodoItem item && Host!.Ui.Notes.GetTodo(item.Id) is { } todo &&
            await TodoDialogs.EditAsync(XamlRoot, Host, todo).ConfigureAwait(true) is { } input)
        {
            Host.EditTodo(item.Id, input);
            SafeRefresh();
        }
    }

    private void OnWeek(object sender, RoutedEventArgs e) => _ = ShowCopyableAsync("My week", Host!.WeekText, "week_copied");

    private void OnStandup(object sender, RoutedEventArgs e) => _ = ShowCopyableAsync("My stand-up", Host!.StandupText, "standup_copied");

    /// <summary>A text made off the UI thread, in an editable box, with Copy (stand-up, week).</summary>
    private async Task ShowCopyableAsync(string title, Func<string> make, string copiedEvent)
    {
        try
        {
            var text = await Task.Run(make).ConfigureAwait(true);
            var box = new TextBox { AcceptsReturn = true, Text = text, TextWrapping = TextWrapping.Wrap, MinHeight = 300, MaxHeight = 520, MinWidth = 460 };
            ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
            var dialog = new ContentDialog
            {
                Title = title, Content = box, PrimaryButtonText = "Copy", CloseButtonText = "Close",
                DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                package.SetText(box.Text.ReplaceLineEndings());   // a TextBox keeps bare \r line breaks
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                Host!.Events.Log(copiedEvent);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Core.AppLog.Error(title + " failed", ex);
        }
    }

    private async void OnLineTodo(object sender, RoutedEventArgs e) => await AddTodoFromLineAsync(sender).ConfigureAwait(true);

    private void OnCopyLine(object sender, RoutedEventArgs e) => CopyLine(sender);

    private void OnStar(object sender, RoutedEventArgs e)
    {
        if (ToggleStar(sender))
        {
            SafeRefresh();
        }
    }

    private async void OnNameVoice(object sender, RoutedEventArgs e)
    {
        if (await NameVoiceAsync(sender).ConfigureAwait(true))
        {
            SafeRefresh();
        }
    }

    private async void OnAddTodo(object sender, RoutedEventArgs e)
    {
        if (await TodoDialogs.AddAsync(XamlRoot, Host!).ConfigureAwait(true) is { } input)
        {
            Host!.AddTodoByHand(input);
            SafeRefresh();
        }
    }

    private void OnOpenMeeting(object sender, RoutedEventArgs e) =>
        App.CurrentApp.OpenPage("Meetings", new MeetingLink((long)((FrameworkElement)sender).Tag));

    private async void OnShowTranscript(object sender, RoutedEventArgs e)
    {
        var id = (long)((FrameworkElement)sender).Tag;
        await ShowText("Transcript", Host!.Transcript(id)).ConfigureAwait(true);
    }

    private void OnTranslateEnglish(object sender, RoutedEventArgs e) => _ = Translate((long)((FrameworkElement)sender).Tag, "English");

    private void OnTranslateHindi(object sender, RoutedEventArgs e) => _ = Translate((long)((FrameworkElement)sender).Tag, "Hindi (Devanagari script)");

    private async Task Translate(long conversationId, string language)
    {
        var working = new ContentDialog { Title = "Translating…", Content = new ProgressRing { IsActive = true }, XamlRoot = XamlRoot };
        _ = working.ShowAsync();
        try
        {
            var result = await Task.Run(() => Host!.TranslateAsync(conversationId, language)).ConfigureAwait(true);
            working.Hide();
            var note = result.Untranslated > 0 ? $"\n\n({result.Untranslated} line(s) could not be translated and are shown as heard.)" : "";
            await ShowText("Translation: " + language.Split(' ')[0], result.Text + note).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            working.Hide();
            await Message("Translation failed", ex.Message).ConfigureAwait(true);
        }
    }

    private async Task ShowText(string title, string text)
    {
        var box = new TextBox { AcceptsReturn = true, Text = text.Length == 0 ? "(no lines)" : text, TextWrapping = TextWrapping.Wrap, IsReadOnly = true, MinHeight = 320, MaxHeight = 520 };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        var dialog = new ContentDialog { Title = title, Content = box, PrimaryButtonText = "Copy", CloseButtonText = "Close", XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(box.Text.ReplaceLineEndings());
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
    }

    // ------------------------------------------------------------------ import a recording

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.MusicLibrary };
        foreach (var ext in Audio.AudioFiles.Extensions)
        {
            picker.FileTypeFilter.Add(ext);
        }

        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.CurrentApp.MainWindowHandle);
        if (await picker.PickSingleFileAsync() is { } file)
        {
            await ImportAsync(file.Path).ConfigureAwait(true);
        }
    }

    private void OnDragOver(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Import this recording";
        }
    }

    private async void OnDrop(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
        {
            return;
        }

        var items = await e.DataView.GetStorageItemsAsync();
        if (items.OfType<Windows.Storage.StorageFile>().FirstOrDefault(f => Audio.AudioFiles.IsSupported(f.Path)) is { } file)
        {
            await ImportAsync(file.Path).ConfigureAwait(true);
        }
    }

    /// <summary>Ask when it was recorded (default: the file's time minus its length), then queue its speech.</summary>
    private async Task ImportAsync(string path)
    {
        if (!Host!.CanImport)
        {
            await Message("Not ready yet", "SvaraSaar is still loading its speech models. Try again in a moment.").ConfigureAwait(true);
            return;
        }

        TimeSpan length;
        try
        {
            length = Audio.AudioFiles.Duration(path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await Message("Cannot read this file", ex.Message).ConfigureAwait(true);
            return;
        }

        var start = File.GetLastWriteTime(path) - length;
        var date = new CalendarDatePicker { Header = "Recorded on", Date = start.Date };
        var time = new TimePicker { Header = "Starting at", ClockIdentifier = "24HourClock", Time = start.TimeOfDay };
        var dialog = new ContentDialog
        {
            Title = "Import " + Path.GetFileName(path),
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = $"{length:h\\:mm\\:ss} long. Its speech is transcribed and noted like a call, on the day it was recorded. " +
                               "The file itself is not changed or kept. Make sure everyone in it knew it was recorded.",
                    },
                    date,
                    time,
                },
            },
            PrimaryButtonText = "Import",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var day = date.Date?.DateTime.Date ?? start.Date;
        var local = day + time.Time;
        var recordedAt = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        ImportBar.Title = "Importing " + Path.GetFileName(path);
        ImportBar.Message = "Finding the speech…";
        ImportBar.Severity = InfoBarSeverity.Informational;
        ImportProgress.Value = 0;
        ImportProgress.Visibility = Visibility.Visible;
        ImportBar.IsOpen = true;
        ImportButton.IsEnabled = false;
        try
        {
            var progress = new Progress<double>(p => ImportProgress.Value = p);
            var result = await Host.ImportRecordingAsync(path, recordedAt, progress).ConfigureAwait(true);
            ImportBar.Severity = InfoBarSeverity.Success;
            ImportBar.Title = "Imported " + result.File;
            ImportBar.Message = result.SpeechClips == 0
                ? "No speech was found in it."
                : $"{result.SpeechClips} speech clips ({result.SpeechSeconds / 60:0.#} min) are queued for speech-to-text. Lines appear under {result.Start:ddd d MMM}.";
            ImportProgress.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ImportBar.Severity = InfoBarSeverity.Error;
            ImportBar.Title = "Import failed";
            ImportBar.Message = ex.Message;
            ImportProgress.Visibility = Visibility.Collapsed;
        }
        finally
        {
            ImportButton.IsEnabled = true;
        }
    }

    private async Task Message(string title, string text) =>
        await new ContentDialog { Title = title, Content = text, CloseButtonText = "OK", XamlRoot = XamlRoot }.ShowAsync();

    private async void OnPause(object sender, RoutedEventArgs e) => await Host!.SetManualPauseAsync(PauseButton.IsChecked == true).ConfigureAwait(true);

    private async void OnPrivate(object sender, RoutedEventArgs e) => await Host!.SetPrivateAsync(PrivateButton.IsChecked == true).ConfigureAwait(true);

    private async void OnAsk(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(args.QueryText))
        {
            return;
        }

        AnswerText.Visibility = Visibility.Visible;
        AnswerText.Text = "Thinking…";
        AnswerQuotes.Visibility = Visibility.Collapsed;
        try
        {
            var a = await Task.Run(() => Host!.AskAsync(args.QueryText)).ConfigureAwait(true);
            AnswerText.Text = a.Answer;
            var quotes = a.Quotes.Select(q => $"“{q}”").Concat(a.QuotesNotFound.Select(q => $"“{q}” (not found in the transcript: check)")).ToList();
            AnswerQuotes.Text = string.Join("\n", quotes);
            AnswerQuotes.Visibility = Show(quotes.Count > 0);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AnswerText.Text = "Could not answer: " + ex.Message;
        }
    }

    private async void OnRecap(object sender, RoutedEventArgs e)
    {
        RecapButton.IsEnabled = false;
        try
        {
            var draft = await Task.Run(() => Host!.DraftRecapAsync()).ConfigureAwait(true);
            if (draft is null)
            {
                await new ContentDialog
                {
                    Title = "Recap",
                    Content = Host!.CanMakeNotes ? "No meeting today yet." : "No model is set. In Claude Code, ask for a recap (it reads the meeting through get_meeting_for_recap), or set a model in Settings.",
                    CloseButtonText = "OK",
                    XamlRoot = XamlRoot,
                }.ShowAsync();
                return;
            }

            var text = $"Subject: {draft.Subject}\n\n{draft.Body}";
            var box = new TextBox { AcceptsReturn = true, Text = text, TextWrapping = TextWrapping.Wrap, MinHeight = 320, MaxHeight = 480 };
            var dialog = new ContentDialog
            {
                Title = "Recap draft: review before sending",
                Content = box,
                PrimaryButtonText = "Copy",
                CloseButtonText = "Close",
                XamlRoot = XamlRoot,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                package.SetText(box.Text.ReplaceLineEndings());
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await new ContentDialog { Title = "Recap failed", Content = ex.Message, CloseButtonText = "OK", XamlRoot = XamlRoot }.ShowAsync();
        }
        finally
        {
            RecapButton.IsEnabled = true;
        }
    }

    private void OnCopyNotice(object sender, RoutedEventArgs e)
    {
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(Host!.Settings.Consent.Notice);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        ConsentCopy.Content = "Copied: paste it in the chat";
        Host.Events.Log("consent_notice_copied", Host.Session?.Meeting?.AppName);
    }

    private async void OnConsent(object sender, RoutedEventArgs e)
    {
        ConsentCopy.Content = "Copy notice for the chat";
        await Host!.ConfirmConsentAsync().ConfigureAwait(true);
        SafeRefresh();
    }

    private async void OnDecline(object sender, RoutedEventArgs e)
    {
        ConsentCopy.Content = "Copy notice for the chat";
        await Host!.DeclineMeetingAsync().ConfigureAwait(true);
        SafeRefresh();
    }

    private async void OnMakeNotes(object sender, RoutedEventArgs e)
    {
        NotesButton.IsEnabled = false;
        try
        {
            var result = await Task.Run(Host!.MakeNotesAsync).ConfigureAwait(true);
            await new ContentDialog { Title = "Notes", Content = result, CloseButtonText = "OK", XamlRoot = XamlRoot }.ShowAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await new ContentDialog { Title = "Notes failed", Content = ex.Message, CloseButtonText = "OK", XamlRoot = XamlRoot }.ShowAsync();
        }
        finally
        {
            NotesButton.IsEnabled = true;
            SafeRefresh();
        }
    }
}
