using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace SvaraSaar.App;

/// <summary>
/// The small dictation indicator at the bottom of the screen: "Listening" with a level meter and a clock, then
/// "Typing…", then what happened. It never takes the keyboard focus, so the text lands in the app you were in.
/// </summary>
public sealed partial class DictationPill : Window
{
    private readonly DispatcherQueueTimer _tick;
    private readonly DispatcherQueueTimer _hide;

    public DictationPill()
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

        _tick = DispatcherQueue.CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(100);
        _tick.Tick += (_, _) => UiGuard.Run("dictation pill", () => Tick?.Invoke());
        _hide = DispatcherQueue.CreateTimer();
        _hide.IsRepeating = false;
        _hide.Tick += (_, _) => UiGuard.Run("dictation pill", AppWindow.Hide);
    }

    /// <summary>Runs every 100 ms while listening (level, clock, auto-stop).</summary>
    public Action? Tick { get; set; }

    public void ShowListening(string hint)
    {
        _hide.Stop();
        Headline.Text = "Listening";
        Detail.Text = hint;
        Detail.Visibility = Visibility.Visible;
        Meter.Visibility = Visibility.Visible;
        Meter.Value = 0;
        Clock.Text = "0:00";
        Clock.Visibility = Visibility.Visible;
        Paint(live: true, "");
        Place();
        AppWindow.Show(activateWindow: false);
        _tick.Start();
    }

    public void Update(double seconds, float level)
    {
        Meter.Value = Math.Clamp(level * 3, 0, 1);       // speech sits around 0.05-0.3
        Clock.Text = TimeSpan.FromSeconds(seconds).ToString(@"m\:ss", System.Globalization.CultureInfo.InvariantCulture);
    }

    public void ShowWorking()
    {
        _tick.Stop();
        Headline.Text = "Typing…";
        Detail.Text = "Turning your words into text on this PC";
        Meter.Visibility = Visibility.Collapsed;
        Clock.Visibility = Visibility.Collapsed;
        Paint(live: false, "");
    }

    /// <summary>Show a result for a moment, then hide.</summary>
    public void ShowMessage(string headline, string detail, string glyph = "")
    {
        _tick.Stop();
        Headline.Text = headline;
        Detail.Text = detail;
        Detail.Visibility = detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Meter.Visibility = Visibility.Collapsed;
        Clock.Visibility = Visibility.Collapsed;
        Paint(live: false, glyph);
        if (!AppWindow.IsVisible)
        {
            Place();
            AppWindow.Show(activateWindow: false);
        }

        _hide.Interval = TimeSpan.FromSeconds(2.2);
        _hide.Start();
    }

    public void Hide()
    {
        _tick.Stop();
        AppWindow.Hide();
    }

    public void ReloadLook() => SystemBackdrop = Look.Backdrop();

    private void Paint(bool live, string glyph)
    {
        Icon.Glyph = glyph;
        Icon.Foreground = (Brush)Application.Current.Resources[live ? "SvLiveBrush" : "AccentTextFillColorPrimaryBrush"];
        Halo.Fill = (Brush)Application.Current.Resources[live ? "SvLiveFill" : "SvSoftAccentFill"];
    }

    /// <summary>Bottom centre of the screen with the mouse (where the user is working), above the taskbar.</summary>
    private void Place()
    {
        var area = DisplayArea.GetFromPoint(new PointInt32(0, 0), DisplayAreaFallback.Primary);
        if (GetCursorPos(out var cursor))
        {
            area = DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Primary);
        }

        var scale = (Content?.XamlRoot?.RasterizationScale) ?? 1.0;
        var width = (int)(380 * scale);
        var height = (int)(66 * scale);
        var work = area.WorkArea;
        AppWindow.MoveAndResize(new RectInt32(work.X + ((work.Width - width) / 2), work.Y + work.Height - height - (int)(24 * scale), width, height));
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
}
