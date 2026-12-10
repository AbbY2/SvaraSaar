using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;

namespace SvaraSaar.App;

/// <summary>
/// Small always-on-top bar at the top of the screen during a call. First it asks for consent (with a
/// ready notice for the meeting chat); while notes are taken it shows the time, pause, mark moment and stop.
/// It hides itself when the call ends. It cannot be moved yet (no title bar), only hidden.
/// </summary>
public sealed partial class MeetingBar : Window
{
    private readonly DispatcherQueueTimer _clock;
    private long? _hiddenForMeeting;

    public MeetingBar()
    {
        InitializeComponent();
        SystemBackdrop = Look.Backdrop();
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsAlwaysOnTop = true;
            p.IsResizable = false;
            p.IsMaximizable = false;
            p.IsMinimizable = false;
            p.SetBorderAndTitleBar(true, false);
        }

        _clock = DispatcherQueue.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(1);
        _clock.Tick += (_, _) => UiGuard.Run("meeting bar", Update);
        Root.Loaded += (_, _) => Place();
    }

    /// <summary>Show or hide to match the session: visible during a meeting unless hidden for this meeting.</summary>
    public void Update()
    {
        var status = App.Host?.Session;
        var meeting = status?.Meeting;
        if (meeting is null || _hiddenForMeeting == meeting.ProcessId)
        {
            if (meeting is null)
            {
                _hiddenForMeeting = null;
            }

            if (AppWindow.IsVisible)
            {
                AppWindow.Hide();
                _clock.Stop();
            }

            return;
        }

        var app = Pretty(meeting.AppName);
        if (status!.NeedsConsent)
        {
            Dot.Fill = new SolidColorBrush(Colors.Orange);
            Headline.Text = $"{app} call: take notes?";
            Detail.Text = "Make sure everyone knows. Copy the notice into the meeting chat, then start" +
                          (App.Host?.StartNotesShortcut is { } key ? $" (or press {key})." : ".");
            ConsentButtons.Visibility = Visibility.Visible;
            ListeningButtons.Visibility = Visibility.Collapsed;
        }
        else
        {
            var since = status.MeetingSince is { } t ? DateTimeOffset.UtcNow - t : TimeSpan.Zero;
            Dot.Fill = new SolidColorBrush(status.Listening ? Colors.IndianRed : Colors.Gray);
            Headline.Text = status.Listening ? $"Taking notes · {app} · {since:h\\:mm\\:ss}" : $"{app} call · not taking notes";
            Detail.Text = status.Listening ? "Audio is transcribed on this PC and deleted." : char.ToUpperInvariant(status.Reason[0]) + status.Reason[1..];
            ConsentButtons.Visibility = Visibility.Collapsed;
            ListeningButtons.Visibility = Visibility.Visible;
            Pause.IsChecked = App.Host!.ManualPause;
        }

        // Live captions: the newest line of this meeting, while taking notes.
        var line = status.Listening && App.Host!.Settings.Appearance.LiveCaptions && App.CurrentApp.Lock?.Locked != true && status.MeetingSince is { } since2
            ? App.Host.Ui.Conversations.LatestLines(1).FirstOrDefault(l => l.At >= since2)
            : null;
        Caption.Visibility = line is null ? Visibility.Collapsed : Visibility.Visible;
        if (line is not null)
        {
            Caption.Text = (line.Speaker.Length > 0 ? line.Speaker + ": " : "") + line.Text;
        }

        if (!AppWindow.IsVisible)
        {
            Place();
            AppWindow.Show(activateWindow: false);
            _clock.Start();
        }
    }

    public void ReloadLook() => SystemBackdrop = Look.Backdrop();

    /// <summary>Show again after "Hide" (from the tray menu).</summary>
    public void ShowAgain()
    {
        _hiddenForMeeting = null;
        Update();
    }

    private void Place()
    {
        var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        var width = (int)(680 * scale);
        var height = (int)((App.Host?.Settings.Appearance.LiveCaptions == true ? 92 : 64) * scale);
        var area = DisplayArea.Primary.WorkArea;
        var saved = App.Host?.Settings.Appearance;
        // Use the remembered place only if it is still on a screen (monitors change).
        if (saved is { BarX: { } x, BarY: { } y } &&
            DisplayArea.GetFromPoint(new PointInt32(x + (width / 2), y + (height / 2)), DisplayAreaFallback.None) is not null)
        {
            AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
            return;
        }

        AppWindow.MoveAndResize(new RectInt32(area.X + ((area.Width - width) / 2), area.Y + (int)(8 * scale), width, height));
    }

    // ---- dragging by the grip: follow the cursor in screen pixels, remember the place on release
    private PointInt32? _dragCursor;
    private PointInt32 _dragWindow;

    private void OnGripPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (GetCursorPos(out var p) && Grip.CapturePointer(e.Pointer))
        {
            _dragCursor = new PointInt32(p.X, p.Y);
            _dragWindow = AppWindow.Position;
        }
    }

    private void OnGripMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_dragCursor is { } start && GetCursorPos(out var p))
        {
            AppWindow.Move(new PointInt32(_dragWindow.X + p.X - start.X, _dragWindow.Y + p.Y - start.Y));
        }
    }

    private void OnGripReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_dragCursor is null)
        {
            return;
        }

        _dragCursor = null;
        Grip.ReleasePointerCaptures();
        if (App.Host is { } host)
        {
            var pos = AppWindow.Position;
            host.SaveSettings(host.Settings with { Appearance = host.Settings.Appearance with { BarX = pos.X, BarY = pos.Y } });
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out CursorPoint point);

    private void OnCopyNotice(object sender, RoutedEventArgs e)
    {
        var package = new DataPackage();
        package.SetText(App.Host?.Settings.Consent.Notice ?? "");
        Clipboard.SetContent(package);
        CopyNotice.Content = "Copied: paste it in the chat";
        App.Host?.Events.Log("consent_notice_copied", App.Host.Session?.Meeting?.AppName);
    }

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        CopyNotice.Content = "Copy notice";
        await (App.Host?.ConfirmConsentAsync() ?? Task.CompletedTask).ConfigureAwait(true);
        Update();
    }

    private async void OnDecline(object sender, RoutedEventArgs e)
    {
        CopyNotice.Content = "Copy notice";
        await (App.Host?.DeclineMeetingAsync() ?? Task.CompletedTask).ConfigureAwait(true);
        Update();
    }

    private async void OnPause(object sender, RoutedEventArgs e)
    {
        await (App.Host?.SetManualPauseAsync(Pause.IsChecked == true) ?? Task.CompletedTask).ConfigureAwait(true);
        Update();
    }

    private void OnMark(object sender, RoutedEventArgs e) => App.Host?.MarkMoment();

    private void OnHide(object sender, RoutedEventArgs e)
    {
        _hiddenForMeeting = App.Host?.Session?.Meeting?.ProcessId;
        Update();
    }

    private static string Pretty(string app) => app switch
    {
        "ms-teams" or "teams" => "Teams",
        "zoom" => "Zoom",
        "msedge" => "Edge",
        "chrome" => "Chrome",
        "firefox" => "Firefox",
        "zen" => "Zen Browser",
        "webex" or "ciscocollabhost" => "Webex",
        _ => char.ToUpperInvariant(app[0]) + app[1..],
    };
}
