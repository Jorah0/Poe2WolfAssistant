namespace Poe2Assistant.Core.Settings;

/// <summary>Parses "Alt+Shift+O" into RegisterHotKey's modifier flags and virtual-key code.</summary>
public static class HotkeyGesture
{
    public static (uint Modifiers, uint VirtualKey) Parse(string text)
    {
        uint mods = 0, vk = 0;
        foreach (var part in (text ?? "").Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToUpperInvariant())
            {
                case "ALT": mods |= 0x1; break;
                case "CTRL" or "CONTROL": mods |= 0x2; break;
                case "SHIFT": mods |= 0x4; break;
                case "WIN": mods |= 0x8; break;
                case var k when k.Length == 1 && char.IsAsciiLetterOrDigit(k[0]): vk = k[0]; break;
                case var f when f.Length is 2 or 3 && f[0] == 'F' && int.TryParse(f[1..], out var n) && n is >= 1 and <= 24: vk = (uint)(0x6F + n); break;
                default: throw new FormatException($"Unknown key '{part}' in hotkey '{text}'");
            }
        }
        // A bare key would steal that key from the game; require at least one modifier.
        if (vk == 0 || mods == 0) throw new FormatException($"Hotkey '{text}' needs a modifier and a key, e.g. Alt+Shift+O");
        return (mods, vk);
    }
}
