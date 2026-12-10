using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace SvaraSaar.App;

/// <summary>
/// Hold-to-talk for dictation (a low-level keyboard hook, because RegisterHotKey reports presses but not
/// releases). Dictation starts only when the hold key has been held alone for 350 ms, so Right Ctrl+C and
/// other shortcuts keep working; pressing any other key while holding cancels it. Keys SvaraSaar types
/// itself (injected) are ignored. The hook only watches for the hold key; nothing typed is read or kept.
/// </summary>
internal static unsafe partial class DictationKeys
{
    private const int WhKeyboardLl = 13;
    private const nint WmKeyDown = 0x0100, WmKeyUp = 0x0101, WmSysKeyDown = 0x0104, WmSysKeyUp = 0x0105;
    private const uint Injected = 0x10;

    private static nint _hook;
    private static uint _holdVk;
    private static bool _down, _other, _started;
    private static DispatcherQueueTimer? _timer;

    public static Action? OnStart { get; set; }

    public static Action? OnStop { get; set; }

    public static Action? OnCancel { get; set; }

    /// <summary>The virtual-key code for a hold-key name, or 0 for none/unknown.</summary>
    public static uint KeyCode(string? name) => (name ?? "").Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant() switch
    {
        "RIGHTCTRL" or "RCTRL" => 0xA3,
        "RIGHTALT" or "RALT" or "ALTGR" => 0xA5,
        "RIGHTSHIFT" or "RSHIFT" => 0xA1,
        "SCROLLLOCK" => 0x91,
        "PAUSE" => 0x13,
        _ => 0,
    };

    /// <summary>Watch <paramref name="holdKey"/> ("" removes the hook). Call on the UI thread.</summary>
    public static bool Apply(string holdKey, DispatcherQueue ui)
    {
        Remove();
        _holdVk = KeyCode(holdKey);
        if (_holdVk == 0)
        {
            return holdKey.Length == 0;
        }

        _timer ??= ui.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(350);
        _timer.IsRepeating = false;
        _timer.Tick += OnHeld;
        _hook = SetWindowsHookExW(WhKeyboardLl, &HookProc, GetModuleHandleW(null), 0);
        return _hook != 0;
    }

    public static void Remove()
    {
        if (_hook != 0)
        {
            UnhookWindowsHookEx(_hook);
            _hook = 0;
        }

        if (_timer is not null)
        {
            _timer.Tick -= OnHeld;
            _timer.Stop();
        }

        _down = _other = _started = false;
    }

    private static void OnHeld(DispatcherQueueTimer sender, object args)
    {
        if (_down && !_other && !_started)
        {
            _started = true;
            Run(OnStart);
        }
    }

    [UnmanagedCallersOnly]
    private static nint HookProc(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var info = (KbdLlHookStruct*)lParam;
            if ((info->Flags & Injected) == 0)
            {
                var isDown = wParam is WmKeyDown or WmSysKeyDown;
                var isUp = wParam is WmKeyUp or WmSysKeyUp;
                if (info->VkCode == _holdVk)
                {
                    if (isDown && !_down)
                    {
                        _down = true;
                        _other = false;
                        _timer?.Start();
                    }
                    else if (isUp)
                    {
                        _down = false;
                        _timer?.Stop();
                        if (_started)
                        {
                            _started = false;
                            Run(OnStop);
                        }
                    }
                }
                else if (isDown && _down)
                {
                    // A shortcut with the hold key (Right Ctrl+C): not dictation.
                    _other = true;
                    _timer?.Stop();
                    if (_started)
                    {
                        _started = false;
                        Run(OnCancel);
                    }
                }
            }
        }

        return CallNextHookEx(0, code, wParam, lParam);
    }

    private static void Run(Action? action)
    {
        try
        {
            action?.Invoke();
        }
#pragma warning disable CA1031 // The keyboard hook must never fail.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Core.AppLog.Error("dictation key failed", e);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetWindowsHookExW(int idHook, delegate* unmanaged<int, nint, nint, nint> lpfn, nint hmod, uint threadId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hhk);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hhk, int code, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);
}
