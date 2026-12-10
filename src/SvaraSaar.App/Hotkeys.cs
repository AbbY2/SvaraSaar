using System.Runtime.InteropServices;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.App;

/// <summary>
/// System-wide shortcuts (RegisterHotKey on the main window, which stays alive in the tray): pause, private
/// mode, mark this moment, quick add. A shortcut another app already owns is reported, not forced.
/// </summary>
internal static unsafe partial class Hotkeys
{
    private const uint WmHotkey = 0x0312;
    private const uint NoRepeat = 0x4000;
    private const int PauseId = 0x5301, PrivateId = 0x5302, MarkId = 0x5303, DictateId = 0x5304, QuickAddId = 0x5305, StartNotesId = 0x5306;

    private static nint _hwnd;
    private static bool _subclassed;
    private static readonly List<int> Registered = [];

    /// <summary>What happened at the last registration, for Settings ("Ctrl+Alt+P: in use by another app").</summary>
    public static IReadOnlyList<string> Status { get; private set; } = [];

    public static Action? OnPause { get; set; }

    public static Action? OnPrivate { get; set; }

    public static Action? OnMark { get; set; }

    /// <summary>Dictation toggle: start, then stop and type.</summary>
    public static Action? OnDictate { get; set; }

    /// <summary>Quick add: the one-line to-do box.</summary>
    public static Action? OnQuickAdd { get; set; }

    /// <summary>Start notes for the call waiting for the user's OK.</summary>
    public static Action? OnStartNotes { get; set; }

    /// <summary>(Re)register the shortcuts from settings on <paramref name="hwnd"/>; <paramref name="dictationToggle"/> is the dictation key.</summary>
    public static void Apply(nint hwnd, HotkeySettings settings, string dictationToggle = "")
    {
        ArgumentNullException.ThrowIfNull(settings);
        Clear();
        _hwnd = hwnd;
        if (!_subclassed)
        {
            _subclassed = SetWindowSubclass(hwnd, &WindowProc, 0x53565253, 0);
        }

        var status = new List<string>();
        var keys = new List<(int Id, string Text, string What)>();
        if (settings.Enabled)
        {
            keys.Add((PauseId, settings.Pause, "pause"));
            keys.Add((PrivateId, settings.PrivateMode, "private mode"));
            keys.Add((MarkId, settings.MarkMoment, "mark moment"));
            keys.Add((QuickAddId, settings.QuickAdd, "add a to-do"));
            keys.Add((StartNotesId, settings.StartNotes, "start notes in the waiting call"));
        }

        keys.Add((DictateId, dictationToggle ?? "", "dictation on/off"));
        {
            foreach (var (id, text, what) in keys)
            {
                if (text.Length == 0)
                {
                    continue;
                }

                if (Shortcut.Parse(text) is not { } s)
                {
                    status.Add($"{text} ({what}): not a shortcut. Use for example Ctrl+Alt+P.");
                }
                else if (RegisterHotKey(hwnd, id, s.Modifiers | NoRepeat, s.Key))
                {
                    Registered.Add(id);
                    status.Add($"{s.Text}: {what}");
                }
                else
                {
                    status.Add($"{s.Text} ({what}): in use by another app. Pick another.");
                }
            }
        }

        Status = status;
    }

    public static void Clear()
    {
        foreach (var id in Registered)
        {
            UnregisterHotKey(_hwnd, id);
        }

        Registered.Clear();
    }

    [UnmanagedCallersOnly]
    private static nint WindowProc(nint hwnd, uint msg, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (msg == WmHotkey)
        {
            var action = (int)wParam switch { PauseId => OnPause, PrivateId => OnPrivate, MarkId => OnMark, DictateId => OnDictate, QuickAddId => OnQuickAdd, StartNotesId => OnStartNotes, _ => null };
            try
            {
                action?.Invoke();
            }
#pragma warning disable CA1031 // A failing shortcut must never take down the window procedure.
            catch (Exception e)
#pragma warning restore CA1031
            {
                Core.AppLog.Error("hotkey failed", e);
            }

            return 0;
        }

        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint hWnd, int id);

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowSubclass(nint hWnd, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [LibraryImport("comctl32.dll")]
    private static partial nint DefSubclassProc(nint hWnd, uint uMsg, nint wParam, nint lParam);
}
