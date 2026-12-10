using Microsoft.UI.Xaml;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.App.Pages;

/// <summary>
/// First run: what SvaraSaar does, how data is protected, the user's responsibility for consent, a few
/// choices, and the model download. Listening starts only after "Start SvaraSaar".
/// </summary>
public sealed partial class WelcomePage : HostPage
{
    public static readonly (string Label, string Code)[] Languages =
    [
        ("Mixed: detect for each piece", ""),
        ("Hindi + English (Hinglish)", "hi"),
        ("English", "en"),
        ("Marathi", "mr"),
        ("Gujarati", "gu"),
        ("Tamil", "ta"),
        ("Telugu", "te"),
        ("Kannada", "kn"),
        ("Malayalam", "ml"),
        ("Bengali", "bn"),
        ("Punjabi", "pa"),
        ("Urdu", "ur"),
    ];

    private bool _filled;

    public WelcomePage()
    {
        InitializeComponent();
        LanguageBox.ItemsSource = Languages.Select(l => l.Label).ToList();
        // Focus lands on the first checkbox and scrolls it into view; start at the top so the welcome header shows.
        Loaded += (_, _) => DispatcherQueue.Enqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, "welcome scroll",
            () => Scroller.ChangeView(null, 0, null, disableAnimation: true));
    }

    protected override bool FollowsLiveChanges => true;

    protected override void Refresh()
    {
        var host = Host!;
        if (!_filled)
        {
            _filled = true;
            MyName.Text = host.Settings.Notes.MyName == "Me" ? "" : host.Settings.Notes.MyName;
            LanguageBox.SelectedIndex = Math.Max(0, Array.FindIndex(Languages, l => l.Code == host.Settings.Speech.Language));
        }

        if (host.DownloadError is { } error)
        {
            ModelText.Text = error;
            RetryButton.Visibility = Visibility.Visible;
        }
        else if (host.Download is { } d)
        {
            ModelText.Text = $"Downloading {d.Purpose.ToLowerInvariant()}: {d.Bytes / 1_000_000} of {d.Total / 1_000_000} MB";
            ModelProgress.Value = d.Percent;
            RetryButton.Visibility = Visibility.Collapsed;
        }
        else if (host.PrefetchTask.IsCompletedSuccessfully)
        {
            ModelText.Text = "Speech models are ready.";
            ModelProgress.Value = 100;
        }
    }

    private void OnUnderstand(object sender, RoutedEventArgs e) => StartButton.IsEnabled = Understand.IsChecked == true;

    private void OnRetry(object sender, RoutedEventArgs e)
    {
        RetryButton.Visibility = Visibility.Collapsed;
        _ = Host!.PrefetchModelsAsync();
    }

    private void OnStart(object sender, RoutedEventArgs e)
    {
        var s = Host!.Settings;
        var name = MyName.Text.Trim().Length > 0 ? MyName.Text.Trim() : "Me";
        var chosen = s with
        {
            Notes = s.Notes with { MyName = name },
            Speakers = s.Speakers with { MyName = name },
            Speech = s.Speech with { Language = Languages[Math.Max(0, LanguageBox.SelectedIndex)].Code },
            Consent = s.Consent with { AskEachMeeting = AskConsent.IsOn },
            Startup = s.Startup with { StartAtLogin = StartAtLogin.IsOn },
        };
        if (StartAtLogin.IsOn)
        {
            _ = EnableStartupAsync();
        }

        Host.CompleteWelcome(chosen);
        App.CurrentApp.FinishWelcome();
    }

    private static async Task EnableStartupAsync()
    {
        try
        {
            if (await AppStartup.SetAsync(true).ConfigureAwait(true) is { } problem)
            {
                Core.AppLog.Info("start at sign-in: " + problem);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Core.AppLog.Error("start at sign-in", ex);
        }
    }
}
