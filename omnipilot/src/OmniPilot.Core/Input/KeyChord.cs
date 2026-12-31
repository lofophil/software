namespace OmniPilot.Core.Input;

/// <summary>一个快捷键，例如 ctrl+shift+s。</summary>
public sealed record KeyChord(IReadOnlyList<ushort> Modifiers, ushort Main)
{
    public const ushort Shift = 0x10, Ctrl = 0x11, Alt = 0x12, Win = 0x5B, Enter = 0x0D, Tab = 0x09, Space = 0x20,
        Delete = 0x2E, Backspace = 0x08, Escape = 0x1B, F4 = 0x73;

    private static readonly Dictionary<string, ushort> Mods = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = Ctrl, ["control"] = Ctrl, ["shift"] = Shift, ["alt"] = Alt, ["win"] = Win, ["windows"] = Win, ["super"] = Win, ["meta"] = Win,
    };

    private static readonly Dictionary<string, ushort> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = Enter, ["return"] = Enter, ["tab"] = Tab, ["space"] = Space, ["esc"] = Escape, ["escape"] = Escape,
        ["backspace"] = Backspace, ["delete"] = Delete, ["del"] = Delete, ["insert"] = 0x2D, ["ins"] = 0x2D,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pgup"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28, ["printscreen"] = 0x2C, ["menu"] = 0x5D,
        ["plus"] = 0xBB, ["="] = 0xBB, ["minus"] = 0xBD, ["-"] = 0xBD, [","] = 0xBC, ["."] = 0xBE, ["/"] = 0xBF,
        [";"] = 0xBA, ["'"] = 0xDE, ["["] = 0xDB, ["]"] = 0xDD, ["\\"] = 0xDC, ["`"] = 0xC0,
    };

    public bool Has(ushort mod) => Modifiers.Contains(mod);
    public bool Is(ushort main, params ushort[] mods) => Main == main && Modifiers.Count == mods.Length && mods.All(Has);
    public bool NoModifiers => Modifiers.Count == 0;

    /// <summary>方向键、Delete 等要带扩展标志，否则会被当作数字键盘。</summary>
    public static bool IsExtended(ushort vk) => vk is (>= 0x21 and <= 0x28) or 0x2C or 0x2D or 0x2E or 0x5B or 0x5C or 0x5D;

    public static bool TryParse(string? s, out KeyChord chord)
    {
        chord = new([], 0);
        if (string.IsNullOrWhiteSpace(s)) return false;
        var parts = s.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var mods = new List<ushort>();
        for (int i = 0; i < parts.Length; i++)
        {
            bool last = i == parts.Length - 1;
            if (Mods.TryGetValue(parts[i], out var m))
            {
                if (last) { if (mods.Count > 0) return false; chord = new([], m); return m == Win; } // 单独按 Win 可以，单独按 Ctrl 没有意义
                if (!mods.Contains(m)) mods.Add(m);
                continue;
            }
            if (!last || !TryKey(parts[i], out var vk)) return false;
            chord = new(mods, vk);
            return true;
        }
        return false;
    }

    private static bool TryKey(string s, out ushort vk)
    {
        if (Names.TryGetValue(s, out vk)) return true;
        if (s.Length == 1 && char.IsAsciiLetterOrDigit(s[0])) { vk = char.ToUpperInvariant(s[0]); return true; }
        if (s.Length is 2 or 3 && s[0] is 'f' or 'F' && int.TryParse(s[1..], out var n) && n is >= 1 and <= 24) { vk = (ushort)(0x6F + n); return true; }
        return false;
    }

    public override string ToString()
    {
        string Name(ushort v) => v switch
        {
            Ctrl => "Ctrl", Shift => "Shift", Alt => "Alt", Win => "Win",
            >= 0x70 and <= 0x87 => "F" + (v - 0x6F),
            >= 0x30 and <= 0x5A => ((char)v).ToString(),
            _ => Names.FirstOrDefault(p => p.Value == v).Key is { } k ? char.ToUpperInvariant(k[0]) + k[1..] : $"0x{v:X2}",
        };
        return string.Join("+", Modifiers.Append(Main).Select(Name));
    }
}
