namespace WalkMode;

/// <summary>A key with optional modifiers, written as "Ctrl+Alt+W". Key codes are Windows virtual keys.</summary>
public readonly record struct Chord(int Key, bool Ctrl, bool Alt, bool Shift)
{
    public const int VkShift = 0x10, VkCtrl = 0x11, VkAlt = 0x12;

    public bool HasModifiers => Ctrl || Alt || Shift;

    private static readonly Dictionary<string, int> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Backspace"] = 0x08, ["Tab"] = 0x09, ["Enter"] = 0x0D, ["Shift"] = VkShift, ["Ctrl"] = VkCtrl,
        ["Alt"] = VkAlt, ["Pause"] = 0x13, ["CapsLock"] = 0x14, ["Escape"] = 0x1B, ["Space"] = 0x20,
        ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["End"] = 0x23, ["Home"] = 0x24, ["Left"] = 0x25, ["Up"] = 0x26,
        ["Right"] = 0x27, ["Down"] = 0x28, ["Insert"] = 0x2D, ["Delete"] = 0x2E,
        ["Num*"] = 0x6A, ["NumPlus"] = 0x6B, ["Num-"] = 0x6D, ["Num."] = 0x6E, ["Num/"] = 0x6F,
    };
    private static readonly Dictionary<int, string> ByCode;

    static Chord()
    {
        for (int c = '0'; c <= '9'; c++) Names[((char)c).ToString()] = c;
        for (int c = 'A'; c <= 'Z'; c++) Names[((char)c).ToString()] = c;
        for (int i = 0; i <= 9; i++) Names["Num" + i] = 0x60 + i;
        for (int i = 1; i <= 24; i++) Names["F" + i] = 0x6F + i;
        ByCode = Names.ToDictionary(p => p.Value, p => p.Key);
    }

    /// <summary>Left and right Shift, Ctrl and Alt count as the same key.</summary>
    public static int Generic(int vk) => vk switch
    {
        0xA0 or 0xA1 => VkShift,
        0xA2 or 0xA3 => VkCtrl,
        0xA4 or 0xA5 => VkAlt,
        _ => vk,
    };

    public static bool TryParse(string? text, out Chord chord)
    {
        chord = default;
        var parts = (text ?? "").Split('+', StringSplitOptions.TrimEntries);
        bool ctrl = false, alt = false, shift = false;
        foreach (var part in parts[..^1])
        {
            if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) ctrl = true;
            else if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase)) alt = true;
            else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase)) shift = true;
            else return false;
        }
        if (!Names.TryGetValue(parts[^1], out int key) &&
            !(parts[^1].StartsWith("Key", StringComparison.OrdinalIgnoreCase) &&
              int.TryParse(parts[^1].AsSpan(3), out key) && key is > 0 and < 255))
            return false;
        chord = new(key, ctrl, alt, shift);
        return true;
    }

    public override string ToString() =>
        (Ctrl ? "Ctrl+" : "") + (Alt ? "Alt+" : "") + (Shift ? "Shift+" : "") +
        (ByCode.TryGetValue(Key, out var name) ? name : "Key" + Key);
}
