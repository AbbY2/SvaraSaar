namespace SvaraSaar.Core.Settings;

/// <summary>A shortcut such as "Ctrl+Alt+P", as Windows modifier flags and a virtual-key code.</summary>
public readonly record struct Shortcut(uint Modifiers, uint Key, string Text)
{
    private const uint Alt = 0x1, Control = 0x2, Shift = 0x4, Win = 0x8;

    /// <summary>Parse "Ctrl+Alt+P", "Ctrl+Shift+F9", "Win+Alt+M". Needs at least one modifier and one key.</summary>
    public static Shortcut? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        uint mods = 0, key = 0;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToUpperInvariant())
            {
                case "CTRL" or "CONTROL": mods |= Control; break;
                case "ALT": mods |= Alt; break;
                case "SHIFT": mods |= Shift; break;
                case "WIN" or "WINDOWS": mods |= Win; break;
                case var k when k.Length == 1 && char.IsAsciiLetterOrDigit(k[0]): key = k[0]; break;
                case var f when f.Length is 2 or 3 && f[0] == 'F' && int.TryParse(f[1..], System.Globalization.CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 24:
                    key = (uint)(0x70 + n - 1);
                    break;
                default: return null;
            }
        }

        return mods == 0 || key == 0 ? null : new Shortcut(mods, key, text.Trim());
    }
}
