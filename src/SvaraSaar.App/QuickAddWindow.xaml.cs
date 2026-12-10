using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SvaraSaar.Core.Text;
using Windows.Graphics;
using Windows.System;

namespace SvaraSaar.App;

/// <summary>
/// Quick add (Ctrl+Alt+T in any app): one line becomes a to-do. The line under the box shows what was understood
/// (due date, reminder, person, priority) while you type. Enter adds it, Esc or clicking away closes it.
/// </summary>
public sealed partial class QuickAddWindow : Window
{
    private QuickTodoResult? _parsed;

    public QuickAddWindow()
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

        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated)
            {
                _hadFocus = true;
            }
            else if (_hadFocus && AppWindow.IsVisible)
            {
                AppWindow.Hide();      // clicked somewhere else after typing here: close, nothing added
            }
        };
    }

    /// <summary>Close on losing focus only once it had it: while appearing, Windows may report "deactivated" first.</summary>
    private bool _hadFocus;

    /// <summary>Called with what was typed when Enter is pressed.</summary>
    public Action<QuickTodoResult>? Add { get; set; }

    public void ShowAndFocus()
    {
        Input.Text = "";
        _parsed = null;
        Preview.Text = "Enter to add · Esc to close";
        _hadFocus = false;
        Place();
        AppWindow.Show();
        Activate();
        // The shortcut gives SvaraSaar the right to take the foreground; use it so typing goes here at once.
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        Input.Focus(FocusState.Programmatic);
    }

    public void ReloadLook() => SystemBackdrop = Look.Backdrop();

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        var text = Input.Text.Trim();
        _parsed = text.Length == 0 ? null : QuickTodo.Parse(text, DateTimeOffset.Now);
        Preview.Text = _parsed is null ? "Enter to add · Esc to close" : $"“{_parsed.Title}” · {_parsed.Describe()} · Enter to add";
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            AppWindow.Hide();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Enter && _parsed is { } todo)
        {
            AppWindow.Hide();
            Add?.Invoke(todo);
            e.Handled = true;
        }
    }

    /// <summary>Near the top of the screen with the mouse, like a search box.</summary>
    private void Place()
    {
        var area = DisplayArea.GetFromPoint(new PointInt32(0, 0), DisplayAreaFallback.Primary);
        if (GetCursorPos(out var cursor))
        {
            area = DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Primary);
        }

        var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;
        var width = (int)(620 * scale);
        var height = (int)(82 * scale);
        var work = area.WorkArea;
        AppWindow.MoveAndResize(new RectInt32(work.X + ((work.Width - width) / 2), work.Y + (int)(work.Height * 0.18), width, height));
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

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);
}
