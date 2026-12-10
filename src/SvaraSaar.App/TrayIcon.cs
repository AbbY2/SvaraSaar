using System.Windows.Input;
using H.NotifyIcon;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace SvaraSaar.App;

/// <summary>Minimal ICommand for tray clicks.</summary>
internal sealed class Command(Action run) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add { }
        remove { }
    }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => run();
}

/// <summary>
/// The notification-area icon: the SvaraSaar mark, with a red dot while taking notes and an amber dot while
/// waiting for your OK or on a problem. Its menu opens the app, pauses, switches private mode, shows the meeting bar, or quits.
/// SvaraSaar keeps running here when the main window is closed.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly TaskbarIcon _icon;
    private readonly ToggleMenuFlyoutItem _pause = new() { Text = "Pause" };
    private readonly ToggleMenuFlyoutItem _private = new() { Text = "Private mode" };
    private readonly DispatcherQueue _ui;
    private string _state = "";

    public TrayIcon(Action open, Action showBar, Action lockNow, Action quickAdd, Action quit)
    {
        _ui = DispatcherQueue.GetForCurrentThread();
        // The tray menu is a native Windows popup menu built from these items (ContextMenuMode.PopupMenu): it runs each
        // item's Command and never raises Click. Every action is sent to the UI thread, and Pause / Private toggle the
        // app's real state (the tick marks follow it in Update).
        var openItem = new MenuFlyoutItem { Text = "Open SvaraSaar", Command = OnUi(open) };
        var barItem = new MenuFlyoutItem { Text = "Show meeting bar", Command = OnUi(showBar) };
        var addItem = new MenuFlyoutItem { Text = "Add a to-do…", Command = OnUi(quickAdd) };
        var lockItem = new MenuFlyoutItem { Text = "Lock with Windows Hello", Command = OnUi(lockNow) };
        var quitItem = new MenuFlyoutItem { Text = "Quit SvaraSaar", Command = OnUi(quit) };
        _pause.Command = OnUi(() => _ = TogglePauseAsync());
        _private.Command = OnUi(() => _ = TogglePrivateAsync());

        var menu = new MenuFlyout();
        foreach (var item in new MenuFlyoutItemBase[] { openItem, addItem, _pause, _private, barItem, lockItem, new MenuFlyoutSeparator(), quitItem })
        {
            menu.Items.Add(item);
        }

        _icon = new TaskbarIcon
        {
            ToolTipText = "SvaraSaar",
            ContextFlyout = menu,
            ContextMenuMode = ContextMenuMode.PopupMenu,
            LeftClickCommand = OnUi(open),
            NoLeftClickDelay = true,
        };
        Update();
        _icon.ForceCreate();
        if (App.Host is not null)
        {
            App.Host.Changed += (_, _) => _ui.Enqueue("tray icon", Update);
        }
    }

    private Command OnUi(Action action) => new(() => _ui.Enqueue("tray menu", action));

    private static async Task TogglePauseAsync()
    {
        if (App.Host is { } host)
        {
            await host.SetManualPauseAsync(!host.ManualPause).ConfigureAwait(true);
        }
    }

    private static async Task TogglePrivateAsync()
    {
        if (App.Host is { } host)
        {
            await host.SetPrivateAsync(!host.PrivateMode).ConfigureAwait(true);
        }
    }

    /// <summary>A short balloon from the tray (for example "SvaraSaar keeps running here").</summary>
    public void Notify(string title, string message) => _icon.ShowNotification(title, message);

    public void Dispose() => _icon.Dispose();

    private void Update()
    {
        var host = App.Host;
        var status = host?.Session;
        var (state, color, tip) = status switch
        {
            { Listening: true } s => ("on", Colors.IndianRed, $"SvaraSaar: taking notes in {s.Meeting?.AppName ?? "this call"}"),
            { NeedsConsent: true } s => ("ask", Colors.Orange, $"SvaraSaar: {s.Meeting?.AppName} call, waiting for your OK"),
            _ when host?.StartError is not null => ("error", Colors.Orange, "SvaraSaar: " + host.StatusText),
            _ => ("off", Colors.Gray, "SvaraSaar: " + (host?.StatusText ?? "starting")),
        };
        _icon.ToolTipText = tip.Length > 127 ? tip[..126] + "…" : tip;      // Windows keeps 128 characters of a tray tip
        _pause.IsChecked = host?.ManualPause == true;
        _private.IsChecked = host?.PrivateMode == true;
        if (state != _state)
        {
            _state = state;
            // The SvaraSaar mark, with a red dot while taking notes and an amber dot while waiting or on a problem.
            var file = state switch { "on" => "TrayListening.ico", "ask" or "error" => "TrayWaiting.ico", _ => "Tray.ico" };
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", file);
            if (File.Exists(path))
            {
                _icon.UpdateIcon(new System.Drawing.Icon(path));
            }
            else
            {
                _icon.IconSource = new GeneratedIconSource
                {
                    Text = "S", FontSize = 36, Foreground = new SolidColorBrush(Colors.White), Background = new SolidColorBrush(color), Size = 64,
                };
            }
        }
    }

    /// <summary>The app icon file (exe, window title bar, taskbar).</summary>
    public static string AppIconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "SvaraSaar.ico");
}
