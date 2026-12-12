namespace TvLauncher.Config;

/// <summary>
/// A key with its modifiers, as launcher.json writes it for a program app's pause key: "Ctrl+P", "Alt+Shift+7", "Space".
/// </summary>
public sealed record KeyChord(int Vk, bool Ctrl = false, bool Alt = false, bool Shift = false)
{
    /// <summary>Reads "Ctrl+P" and the like: Ctrl, Alt and Shift once each, then a letter, a digit or Space. Null when unreadable.</summary>
    public static KeyChord? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('+').Select(p => p.Trim()).ToArray();
        bool ctrl = false, alt = false, shift = false;
        foreach (var modifier in parts[..^1])
        {
            ref var flag = ref ctrl;
            if (modifier.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) flag = ref ctrl;
            else if (modifier.Equals("Alt", StringComparison.OrdinalIgnoreCase)) flag = ref alt;
            else if (modifier.Equals("Shift", StringComparison.OrdinalIgnoreCase)) flag = ref shift;
            else return null;
            if (flag) return null;
            flag = true;
        }

        var key = parts[^1];
        int vk;
        if (key.Equals("Space", StringComparison.OrdinalIgnoreCase)) vk = 0x20;
        else if (key.Length == 1 && char.IsAsciiLetter(key[0])) vk = char.ToUpperInvariant(key[0]);
        else if (key.Length == 1 && char.IsAsciiDigit(key[0])) vk = key[0];
        else return null;
        return new KeyChord(vk, ctrl, alt, shift);
    }

    /// <summary>The text form, such as "Ctrl+P".</summary>
    public override string ToString() =>
        (Ctrl ? "Ctrl+" : "") + (Alt ? "Alt+" : "") + (Shift ? "Shift+" : "") + (Vk == 0x20 ? "Space" : ((char)Vk).ToString());
}
