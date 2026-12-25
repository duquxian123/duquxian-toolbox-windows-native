using System.Text.RegularExpressions;

namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>Windows 虚拟键码 ↔ HID 用法码、组合键文本、宏字节编码（移植自 shared/keyboard.ts）。</summary>
public static class KeyboardMap
{
    private static readonly Dictionary<int, int> HidByWindowsKey = new()
    {
        [8] = 0x2a,
        [9] = 0x2b,
        [13] = 0x28,
        [27] = 0x29,
        [32] = 0x2c,
        [33] = 0x4b,
        [34] = 0x4e,
        [35] = 0x4d,
        [36] = 0x4a,
        [37] = 0x50,
        [38] = 0x52,
        [39] = 0x4f,
        [40] = 0x51,
        [45] = 0x49,
        [46] = 0x4c,
        [48] = 0x27,
        [49] = 0x1e,
        [50] = 0x1f,
        [51] = 0x20,
        [52] = 0x21,
        [53] = 0x22,
        [54] = 0x23,
        [55] = 0x24,
        [56] = 0x25,
        [57] = 0x26,
        [65] = 0x04,
        [66] = 0x05,
        [67] = 0x06,
        [68] = 0x07,
        [69] = 0x08,
        [70] = 0x09,
        [71] = 0x0a,
        [72] = 0x0b,
        [73] = 0x0c,
        [74] = 0x0d,
        [75] = 0x0e,
        [76] = 0x0f,
        [77] = 0x10,
        [78] = 0x11,
        [79] = 0x12,
        [80] = 0x13,
        [81] = 0x14,
        [82] = 0x15,
        [83] = 0x16,
        [84] = 0x17,
        [85] = 0x18,
        [86] = 0x19,
        [87] = 0x1a,
        [88] = 0x1b,
        [89] = 0x1c,
        [90] = 0x1d,
        [112] = 0x3a,
        [113] = 0x3b,
        [114] = 0x3c,
        [115] = 0x3d,
        [116] = 0x3e,
        [117] = 0x3f,
        [118] = 0x40,
        [119] = 0x41,
        [120] = 0x42,
        [121] = 0x43,
        [122] = 0x44,
        [123] = 0x45,
        [186] = 0x33,
        [187] = 0x2e,
        [188] = 0x36,
        [189] = 0x2d,
        [190] = 0x37,
        [191] = 0x38,
        [192] = 0x35,
        [219] = 0x2f,
        [220] = 0x31,
        [221] = 0x30,
        [222] = 0x34,
    };

    private static readonly Dictionary<int, byte[]> SpecialMacroKeys = new()
    {
        [91] = new byte[] { 0x01, 0x08, 0x00 },
        [92] = new byte[] { 0x01, 0x80, 0x00 },
        [160] = new byte[] { 0x01, 0x02, 0x00 },
        [161] = new byte[] { 0x01, 0x20, 0x00 },
        [162] = new byte[] { 0x01, 0x01, 0x00 },
        [163] = new byte[] { 0x01, 0x10, 0x00 },
        [164] = new byte[] { 0x01, 0x04, 0x00 },
        [165] = new byte[] { 0x01, 0x40, 0x00 },
    };

    private static readonly Dictionary<string, int> VkByLabel = new()
    {
        ["backspace"] = 8,
        ["tab"] = 9,
        ["enter"] = 13,
        ["return"] = 13,
        ["escape"] = 27,
        ["esc"] = 27,
        ["space"] = 32,
        ["pageup"] = 33,
        ["pagedown"] = 34,
        ["end"] = 35,
        ["home"] = 36,
        ["left"] = 37,
        ["up"] = 38,
        ["right"] = 39,
        ["down"] = 40,
        ["insert"] = 45,
        ["delete"] = 46,
        ["leftshift"] = 160,
        ["rightshift"] = 161,
        ["leftctrl"] = 162,
        ["rightctrl"] = 163,
        ["leftalt"] = 164,
        ["rightalt"] = 165,
        ["lshift"] = 160,
        ["rshift"] = 161,
        ["lctrl"] = 162,
        ["rctrl"] = 163,
        ["lalt"] = 164,
        ["ralt"] = 165,
        ["leftwin"] = 91,
        ["rightwin"] = 92,
        ["lwin"] = 91,
        ["rwin"] = 92,
    };

    private static readonly Dictionary<string, int> ShortcutKeys = new()
    {
        ["backspace"] = 8,
        ["tab"] = 9,
        ["enter"] = 13,
        ["escape"] = 27,
        ["esc"] = 27,
        ["space"] = 32,
        ["pageup"] = 33,
        ["pagedown"] = 34,
        ["end"] = 35,
        ["home"] = 36,
        ["left"] = 37,
        ["up"] = 38,
        ["right"] = 39,
        ["down"] = 40,
        ["insert"] = 45,
        ["delete"] = 46,
        ["-"] = 189,
        ["="] = 187,
        ["["] = 219,
        ["]"] = 221,
        ["\\"] = 220,
        [";"] = 186,
        ["'"] = 222,
        [","] = 188,
        ["."] = 190,
        ["/"] = 191,
        ["`"] = 192,
    };

    private static readonly Dictionary<string, int> SpecialDomCodes = new()
    {
        ["ShiftLeft"] = 160,
        ["ShiftRight"] = 161,
        ["ControlLeft"] = 162,
        ["ControlRight"] = 163,
        ["AltLeft"] = 164,
        ["AltRight"] = 165,
        ["MetaLeft"] = 91,
        ["MetaRight"] = 92,
    };

    private static readonly Regex FunctionKeyPattern = new("^f([1-9]|1[0-2])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LetterPattern = new("^[A-Za-z]$", RegexOptions.CultureInvariant);
    private static readonly Regex DigitPattern = new("^[0-9]$", RegexOptions.CultureInvariant);
    private static readonly Regex LegacyMacroPattern = new(@"^\S+\s+(\d+)ms\s+([↓↑])\s+(.+?)\s+(\d+)$", RegexOptions.CultureInvariant);

    public static string NormalizeHex(string value, int maxBytes = 16)
    {
        var chars = new List<char>(value.Length);
        foreach (var ch in value)
        {
            if (ch is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F')
            {
                chars.Add(char.ToUpperInvariant(ch));
            }
        }

        int maxChars = maxBytes * 2;
        return new string(chars.Take(maxChars).ToArray());
    }

    public static int? HidUsageForWindowsKey(int keyCode)
        => HidByWindowsKey.TryGetValue(keyCode, out var usage) ? usage : null;

    public static RecordedKey KeyFromKeyboardEvent(KeyboardEventData e)
    {
        var code = e.Code;
        bool left = e.Location != 2;
        int detectedWindowsKey = SpecialDomCodes.TryGetValue(code, out var special)
            ? special
            : code.StartsWith("Shift", StringComparison.Ordinal)
                ? (left ? 160 : 161)
                : 0;
        int windowsKeyCode = detectedWindowsKey != 0 ? detectedWindowsKey : e.KeyCode;
        string label;
        if (code == "Space")
        {
            label = "Space";
        }
        else if (code.StartsWith("Key", StringComparison.Ordinal))
        {
            label = code[3..];
        }
        else if (code.StartsWith("Digit", StringComparison.Ordinal))
        {
            label = code[5..];
        }
        else
        {
            label = code switch
            {
                "NumpadAdd" => "+",
                "NumpadSubtract" => "-",
                "NumpadMultiply" => "*",
                "NumpadDivide" => "/",
                "NumpadDecimal" => ".",
                _ => code.StartsWith("Numpad", StringComparison.Ordinal) ? code["Numpad".Length..] : code,
            };
        }

        return new RecordedKey(
            label.Length == 0 ? e.Key : label,
            windowsKeyCode != 0 ? windowsKeyCode : e.KeyCode);
    }

    public static KeyBindingResult? BindingFromKeyboardEvent(KeyboardEventData e)
    {
        if (e.Key is "Shift" or "Control" or "Alt" or "Meta")
        {
            return null;
        }

        var key = KeyFromKeyboardEvent(e);
        var usage = HidUsageForWindowsKey(key.WindowsKeyCode);
        if (usage is null)
        {
            return null;
        }

        int mask = 0;
        var labels = new List<string>();
        if (e.CtrlKey)
        {
            mask |= 0x01;
            labels.Add("Ctrl");
        }

        if (e.ShiftKey)
        {
            mask |= 0x02;
            labels.Add("Shift");
        }

        if (e.AltKey)
        {
            mask |= 0x04;
            labels.Add("Alt");
        }

        if (e.MetaKey)
        {
            mask |= 0x08;
            labels.Add("Win");
        }

        labels.Add(key.Label);
        var code = mask != 0
            ? $"05{mask:X2}{usage.Value:X2}"
            : $"00{usage.Value:X2}00";
        return new KeyBindingResult(code, string.Join("+", labels));
    }

    public static int WindowsKeyCodeFromLabel(string label)
    {
        var normalized = label.Trim().ToLowerInvariant();
        if (VkByLabel.TryGetValue(normalized, out var known))
        {
            return known;
        }

        if (FunctionKeyPattern.IsMatch(normalized))
        {
            return 111 + int.Parse(normalized[1..], System.Globalization.CultureInfo.InvariantCulture);
        }

        if (LetterPattern.IsMatch(normalized))
        {
            return char.ToUpperInvariant(normalized[0]);
        }

        if (DigitPattern.IsMatch(normalized))
        {
            return normalized[0];
        }

        return ShortcutKeys.TryGetValue(normalized, out var shortcut) ? shortcut : 0;
    }

    public static KeyBindingResult? ShortcutFromText(string input)
    {
        var parts = input
            .Split('+')
            .Select(part => part.Trim())
            .Where(part => part.Length > 0)
            .ToList();
        if (parts.Count == 0)
        {
            return null;
        }

        var key = parts[^1];
        var modifiers = new HashSet<string>(parts.Take(parts.Count - 1).Select(part => part.ToLowerInvariant()), StringComparer.Ordinal);
        int windowsKey = ShortcutKeys.TryGetValue(key.ToLowerInvariant(), out var known) ? known : 0;
        if (windowsKey == 0 && LetterPattern.IsMatch(key))
        {
            windowsKey = char.ToUpperInvariant(key[0]);
        }

        if (windowsKey == 0 && DigitPattern.IsMatch(key))
        {
            windowsKey = key[0];
        }

        if (windowsKey == 0 && FunctionKeyPattern.IsMatch(key))
        {
            windowsKey = 111 + int.Parse(key[1..], System.Globalization.CultureInfo.InvariantCulture);
        }

        var usage = HidUsageForWindowsKey(windowsKey);
        if (usage is null)
        {
            return null;
        }

        int mask = 0;
        if (modifiers.Contains("ctrl") || modifiers.Contains("control"))
        {
            mask |= 0x01;
        }

        if (modifiers.Contains("shift"))
        {
            mask |= 0x02;
        }

        if (modifiers.Contains("alt"))
        {
            mask |= 0x04;
        }

        if (modifiers.Contains("win") || modifiers.Contains("meta"))
        {
            mask |= 0x08;
        }

        var code = mask != 0
            ? $"05{mask:X2}{usage.Value:X2}"
            : $"00{usage.Value:X2}00";
        var labels = new List<string>();
        if ((mask & 0x01) != 0)
        {
            labels.Add("Ctrl");
        }

        if ((mask & 0x02) != 0)
        {
            labels.Add("Shift");
        }

        if ((mask & 0x04) != 0)
        {
            labels.Add("Alt");
        }

        if ((mask & 0x08) != 0)
        {
            labels.Add("Win");
        }

        labels.Add(key);
        return new KeyBindingResult(code, string.Join("+", labels));
    }

    /// <summary>该 Windows 虚拟键码是否可以作为宏步骤录制/追加（普通键或特殊扩展键）。</summary>
    public static bool IsSupportedMacroKey(int keyCode)
        => SpecialMacroKeys.ContainsKey(keyCode) || HidByWindowsKey.ContainsKey(keyCode);

    public static byte[] MacroCode(int keyCode, bool down, double delayMs)
    {
        bool hasSpecial = SpecialMacroKeys.TryGetValue(keyCode, out var specialToken);
        var usage = HidUsageForWindowsKey(keyCode);
        if (!hasSpecial && usage is null)
        {
            return Array.Empty<byte>();
        }

        var token = hasSpecial
            ? new byte[] { specialToken![0], specialToken[1], specialToken[2] }
            : new byte[] { 0x00, (byte)usage!.Value, 0x00 };
        if (down)
        {
            if (hasSpecial)
            {
                token[2] |= 0x80;
            }
            else
            {
                token[1] |= 0x80;
            }
        }

        double rounded = Math.Round(delayMs, MidpointRounding.AwayFromZero);
        int delay = (int)Math.Max(0, Math.Min(0xffff, rounded));
        return new byte[]
        {
            token[0],
            token[1],
            token[2],
            (byte)(delay & 0xff),
            (byte)((delay >> 8) & 0xff),
        };
    }

    public static MacroStep? ParseLegacyMacroStep(string value)
    {
        var match = LegacyMacroPattern.Match(value.Trim());
        if (!match.Success)
        {
            return null;
        }

        int windowsKeyCode = int.Parse(match.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
        string label = match.Groups[3].Value.Trim();
        return new MacroStep
        {
            DelayMs = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
            Down = match.Groups[2].Value == "↓",
            Label = label,
            WindowsKeyCode = windowsKeyCode != 0 ? windowsKeyCode : WindowsKeyCodeFromLabel(label),
        };
    }
}
