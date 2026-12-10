using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SvaraSaar.App.Pages;

namespace SvaraSaar.App;

public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Type> Pages = new()
    {
        ["Today"] = typeof(TodayPage),
        ["Ask"] = typeof(AskPage),
        ["Topics"] = typeof(TopicsPage),
        ["Board"] = typeof(BoardPage),
        ["People"] = typeof(PeoplePage),
        ["Notes"] = typeof(NotesPage),
        ["Search"] = typeof(SearchPage),
        ["Commitments"] = typeof(CommitmentsPage),
        ["Usage"] = typeof(UsagePage),
        ["Compliance"] = typeof(CompliancePage),
        ["Team"] = typeof(TeamPage),
        ["Meetings"] = typeof(MeetingsPage),
        ["Insights"] = typeof(InsightsPage),
        ["Settings"] = typeof(SettingsPage),
    };

    private object? _pendingParameter;

    public MainWindow()
    {
        InitializeComponent();
        SystemBackdrop = Look.Backdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        if (File.Exists(TrayIcon.AppIconPath))
        {
            AppWindow.SetIcon(TrayIcon.AppIconPath);
        }

        AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820));
        if (App.StartupError is { } error)
        {
            Nav.Content = StartupErrorView(error);
            return;
        }

        if (App.Host is { } host)
        {
            host.Changed += (_, _) => DispatcherQueue.Enqueue("status bar", UpdateStatus);
        }

        if (App.CurrentApp.Lock is { } appLock)
        {
            appLock.Changed += (_, _) => DispatcherQueue.Enqueue("lock screen", ApplyLock);
            Activated += (_, e) =>
            {
                if (e.WindowActivationState == WindowActivationState.Deactivated)
                {
                    appLock.WindowAway(DateTimeOffset.Now);
                }
                else
                {
                    appLock.WindowBack(DateTimeOffset.Now);
                }
            };
            ApplyLock();
        }

        UpdateStatus();
        if (App.Host?.Settings.Appearance.WelcomeDone == false)
        {
            // First run: the welcome replaces the navigation until it is finished.
            Nav.IsPaneVisible = false;
            AppTitleBar.IsPaneToggleButtonVisible = false;
            GlobalAsk.Visibility = Visibility.Collapsed;
            ContentFrame.Navigate(typeof(WelcomePage));
            return;
        }

        Nav.SelectedItem = Nav.MenuItems[0];
        if (App.Host?.RestoreOutcome is { } outcome)
        {
            Nav.Loaded += async (_, _) => await new ContentDialog
            {
                Title = outcome.StartsWith("Restored", StringComparison.Ordinal) ? "Backup restored" : "Backup not restored",
                Content = new TextBlock { Text = outcome, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                CloseButtonText = "OK",
                XamlRoot = Nav.XamlRoot,
            }.ShowAsync();
        }
    }

    /// <summary>Show the unlock screen in place of everything (or take it away).</summary>
    private void ApplyLock()
    {
        var locked = App.CurrentApp.Lock?.Locked == true && App.Host?.Settings.Appearance.WelcomeDone == true;
        LockView.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        Nav.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
        GlobalAsk.Visibility = locked || !Nav.IsPaneVisible ? Visibility.Collapsed : Visibility.Visible;
        AppTitleBar.IsPaneToggleButtonVisible = !locked && Nav.IsPaneVisible;
        if (locked)
        {
            LockText.Text = "Your meetings are hidden. Listening carries on as usual.";
            // A recap, transcript or translation left open would sit on top of the lock: close it.
            if (Content?.XamlRoot is { } root)
            {
                foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
                {
                    if (popup.Child is ContentDialog dialog)
                    {
                        dialog.Hide();
                    }
                    else
                    {
                        popup.IsOpen = false;
                    }
                }
            }
        }
    }

    /// <summary>Ask Windows Hello now (the window was just opened from the tray or launched again).</summary>
    public async Task PromptUnlockAsync()
    {
        if (App.CurrentApp.Lock is not { Locked: true } appLock || !UnlockButton.IsEnabled)
        {
            return;
        }

        UnlockButton.IsEnabled = false;
        try
        {
            var (unlocked, message) = await appLock.UnlockAsync(WinRT.Interop.WindowNative.GetWindowHandle(this)).ConfigureAwait(true);
            if (!unlocked)
            {
                LockText.Text = $"Not unlocked: {message} Your meetings stay hidden; listening carries on as usual.";
            }
            else if (message is not null)
            {
                await new ContentDialog
                {
                    Title = "Lock turned off",
                    Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    CloseButtonText = "OK",
                    XamlRoot = Content.XamlRoot,
                }.ShowAsync();
            }
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            LockText.Text = "Windows Hello could not be reached: " + e.Message;
        }
        finally
        {
            UnlockButton.IsEnabled = true;
        }
    }

    private void OnUnlock(object sender, RoutedEventArgs e) => _ = PromptUnlockAsync();

    /// <summary>The database could not be opened (for example a damaged file): say why and offer the newest backup.</summary>
    private static StackPanel StartupErrorView(string error)
    {
        var panel = new StackPanel { Margin = new Thickness(36), Spacing = 14, MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(new TextBlock { Text = "SvaraSaar could not open its data", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        panel.Children.Add(new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        var paths = new Core.AppPaths();
        if (AppHost.NewestLocalBackup(paths) is not { } backup)
        {
            panel.Children.Add(new TextBlock { Text = "No backup was found on this PC. The error log is in " + paths.LogsDir + ".", TextWrapping = TextWrapping.Wrap });
            return panel;
        }

        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = $"A backup from {backup.At.ToLocalTime():dddd d MMM yyyy, HH:mm} is available. Restoring puts it in place and keeps the " +
                   "current file next to it (svarasaar.db.before-restore-…), so nothing is thrown away.",
        });
        var button = new Button { Content = "Restore this backup and restart", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            AppHost.ScheduleRestoreWithoutHost(paths, backup);
            await App.CurrentApp.RestartAsync().ConfigureAwait(true);
        };
        panel.Children.Add(button);
        return panel;
    }

    /// <summary>The welcome is done: show the normal app on the Today page.</summary>
    public void ShowApp()
    {
        Nav.IsPaneVisible = true;
        AppTitleBar.IsPaneToggleButtonVisible = true;
        GlobalAsk.Visibility = Visibility.Visible;
        Nav.SelectedItem = Nav.MenuItems[0];
        ContentFrame.Navigate(typeof(TodayPage));
        ContentFrame.BackStack.Clear();
    }

    /// <summary>After the look changed: new window material, and reload the page so it picks up the new brushes.</summary>
    public void ReloadLook()
    {
        SystemBackdrop = Look.Backdrop();
        if (ContentFrame.CurrentSourcePageType is { } page)
        {
            ContentFrame.Navigate(page);
            ContentFrame.BackStack.Clear();
        }
    }

    /// <summary>Open a page by its tag (Today, Ask, Topics…), optionally with a parameter such as a question.</summary>
    public void Open(string tag, object? parameter = null)
    {
        _pendingParameter = parameter;
        var item = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (i.Tag as string) == tag);
        if (item is not null && !ReferenceEquals(Nav.SelectedItem, item))
        {
            Nav.SelectedItem = item;      // navigates in OnSelectionChanged
        }
        else
        {
            ContentFrame.Navigate(Pages[tag], _pendingParameter);
            _pendingParameter = null;
        }
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var page = args.IsSettingsSelected ? "Settings" : (args.SelectedItemContainer?.Tag as string ?? "Today");
        ContentFrame.Navigate(Pages[page], _pendingParameter);
        _pendingParameter = null;
    }

    private void OnPaneToggle(TitleBar sender, object args) => Nav.IsPaneOpen = !Nav.IsPaneOpen;

    private void OnGlobalAsk(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (!string.IsNullOrWhiteSpace(args.QueryText))
        {
            Open("Ask", args.QueryText.Trim());
            sender.Text = "";
        }
    }

    /// <summary>The title-bar pill: red while taking notes, amber while waiting for your OK, grey otherwise.</summary>
    private void UpdateStatus()
    {
        var host = App.Host;
        var session = host?.Session;
        var (text, brush) = session switch
        {
            { Listening: true } s => ($"Taking notes · {s.Meeting?.AppName ?? "call"}", (Brush)Application.Current.Resources["SvLiveBrush"]),
            { NeedsConsent: true } s => ($"{s.Meeting?.AppName} call · waiting for your OK", (Brush)Application.Current.Resources["SvWaitBrush"]),
            _ when host?.StartError is not null => ("Needs attention", (Brush)Application.Current.Resources["SvWaitBrush"]),
            _ when host?.ManualPause == true => ("Paused", new SolidColorBrush(Colors.Gray)),
            _ when host?.PrivateMode == true => ("Private mode", new SolidColorBrush(Colors.Gray)),
            _ => ("Waiting for a call", new SolidColorBrush(Colors.Gray)),
        };
        StatusText.Text = host is null ? "Not running" : text;
        StatusDot.Fill = brush;
    }
}
