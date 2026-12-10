using System.Runtime.InteropServices;

namespace SvaraSaar.App;

/// <summary>
/// Types text into whatever app has the keyboard focus, as Unicode key presses (SendInput), so it works in
/// browsers, Office, Teams, terminals and Devanagari alike, and the clipboard is left alone. Waits until the
/// user has let go of Ctrl/Alt/Shift/Win first, so the text cannot turn into shortcuts.
/// </summary>
internal static partial class TextTyper
{
    private const uint InputKeyboard = 1;
    private const uint KeyUp = 0x0002, Unicode = 0x0004;
    private const ushort Return = 0x0D;

    public static async Task<bool> TypeAsync(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return true;
        }

        // Up to 2 s for the shortcut keys to be released.
        for (var i = 0; i < 40 && ModifiersDown(); i++)
        {
            await Task.Delay(50).ConfigureAwait(false);
        }

        if (ModifiersDown())
        {
            return false;
        }

        var inputs = new List<Input>(text.Length * 2);
        foreach (var c in text.Replace("\r\n", "\n", StringComparison.Ordinal))
        {
            if (c == '\n')
            {
                inputs.Add(Key(Return, 0, 0));
                inputs.Add(Key(Return, 0, KeyUp));
                continue;
            }

            inputs.Add(Key(0, c, Unicode));
            inputs.Add(Key(0, c, Unicode | KeyUp));
        }

        // Small batches keep slow apps (remote desktops, Electron) from dropping characters.
        var all = inputs.ToArray();
        for (var start = 0; start < all.Length; start += 64)
        {
            var count = Math.Min(64, all.Length - start);
            if (!Send(all, start, count))
            {
                return false;
            }

            await Task.Delay(5).ConfigureAwait(false);
        }

        return true;
    }

    private static unsafe bool Send(Input[] all, int start, int count)
    {
        fixed (Input* p = &all[start])
        {
            return SendInput((uint)count, p, sizeof(Input)) == count;
        }
    }

    private static readonly int[] Modifiers = [0x10, 0x11, 0x12, 0x5B, 0x5C];   // Shift, Ctrl, Alt, LWin, RWin

    private static bool ModifiersDown() => Modifiers.Any(vk => (GetAsyncKeyState(vk) & 0x8000) != 0);

    private static Input Key(ushort vk, ushort scan, uint flags) =>
        new() { Type = InputKeyboard, Keyboard = new KeyboardInput { Vk = vk, Scan = scan, Flags = flags } };

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    // INPUT is a union; the mouse member is the largest, so pad to its size (32 bytes on x64).
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)]
        public uint Type;

        [FieldOffset(8)]
        public KeyboardInput Keyboard;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static unsafe partial uint SendInput(uint count, Input* inputs, int size);

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int vk);
}
