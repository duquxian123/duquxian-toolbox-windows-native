using System.Text.RegularExpressions;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

public sealed record KeyboardKeyChoice(int Usage, string Label, string Group)
{
    public override string ToString() => Label;
}

public sealed record MouseMacroButtonChoice(int Code, string Label)
{
    public override string ToString() => Label;
}

/// <summary>键盘 HID 用途码表与宏步骤按钮表（移植自 renderer/keycodes.ts）。</summary>
public static class TsgKeycodes
{
    public static readonly IReadOnlyDictionary<string, int> KeyboardUsageByCode = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["KeyA"] = 0x04, ["KeyB"] = 0x05, ["KeyC"] = 0x06, ["KeyD"] = 0x07, ["KeyE"] = 0x08,
        ["KeyF"] = 0x09, ["KeyG"] = 0x0a, ["KeyH"] = 0x0b, ["KeyI"] = 0x0c, ["KeyJ"] = 0x0d,
        ["KeyK"] = 0x0e, ["KeyL"] = 0x0f, ["KeyM"] = 0x10, ["KeyN"] = 0x11, ["KeyO"] = 0x12,
        ["KeyP"] = 0x13, ["KeyQ"] = 0x14, ["KeyR"] = 0x15, ["KeyS"] = 0x16, ["KeyT"] = 0x17,
        ["KeyU"] = 0x18, ["KeyV"] = 0x19, ["KeyW"] = 0x1a, ["KeyX"] = 0x1b, ["KeyY"] = 0x1c,
        ["KeyZ"] = 0x1d,
        ["Digit1"] = 0x1e, ["Digit2"] = 0x1f, ["Digit3"] = 0x20, ["Digit4"] = 0x21, ["Digit5"] = 0x22,
        ["Digit6"] = 0x23, ["Digit7"] = 0x24, ["Digit8"] = 0x25, ["Digit9"] = 0x26, ["Digit0"] = 0x27,
        ["Enter"] = 0x28, ["Escape"] = 0x29, ["Backspace"] = 0x2a, ["Tab"] = 0x2b, ["Space"] = 0x2c,
        ["Minus"] = 0x2d, ["Equal"] = 0x2e, ["BracketLeft"] = 0x2f, ["BracketRight"] = 0x30,
        ["Backslash"] = 0x31, ["IntlHash"] = 0x32, ["Semicolon"] = 0x33, ["Quote"] = 0x34,
        ["Backquote"] = 0x35, ["Comma"] = 0x36, ["Period"] = 0x37, ["Slash"] = 0x38, ["CapsLock"] = 0x39,
        ["F1"] = 0x3a, ["F2"] = 0x3b, ["F3"] = 0x3c, ["F4"] = 0x3d, ["F5"] = 0x3e, ["F6"] = 0x3f,
        ["F7"] = 0x40, ["F8"] = 0x41, ["F9"] = 0x42, ["F10"] = 0x43, ["F11"] = 0x44, ["F12"] = 0x45,
        ["PrintScreen"] = 0x46, ["ScrollLock"] = 0x47, ["Pause"] = 0x48, ["Insert"] = 0x49, ["Home"] = 0x4a,
        ["PageUp"] = 0x4b, ["Delete"] = 0x4c, ["End"] = 0x4d, ["PageDown"] = 0x4e,
        ["ArrowRight"] = 0x4f, ["ArrowLeft"] = 0x50, ["ArrowDown"] = 0x51, ["ArrowUp"] = 0x52,
        ["NumLock"] = 0x53, ["NumpadDivide"] = 0x54, ["NumpadMultiply"] = 0x55, ["NumpadSubtract"] = 0x56,
        ["NumpadAdd"] = 0x57, ["NumpadEnter"] = 0x58, ["Numpad1"] = 0x59, ["Numpad2"] = 0x5a,
        ["Numpad3"] = 0x5b, ["Numpad4"] = 0x5c, ["Numpad5"] = 0x5d, ["Numpad6"] = 0x5e,
        ["Numpad7"] = 0x5f, ["Numpad8"] = 0x60, ["Numpad9"] = 0x61, ["Numpad0"] = 0x62,
        ["NumpadDecimal"] = 0x63, ["IntlBackslash"] = 0x64, ["ContextMenu"] = 0x65,
        ["F13"] = 0x68, ["F14"] = 0x69, ["F15"] = 0x6a, ["F16"] = 0x6b, ["F17"] = 0x6c, ["F18"] = 0x6d,
        ["F19"] = 0x6e, ["F20"] = 0x6f, ["F21"] = 0x70, ["F22"] = 0x71, ["F23"] = 0x72, ["F24"] = 0x73,
        ["ControlLeft"] = 0xe0, ["ShiftLeft"] = 0xe1, ["AltLeft"] = 0xe2, ["MetaLeft"] = 0xe3,
        ["ControlRight"] = 0xe4, ["ShiftRight"] = 0xe5, ["AltRight"] = 0xe6, ["MetaRight"] = 0xe7,
    };

    private static readonly IReadOnlyDictionary<int, string> KeyboardLabelOverrides = new Dictionary<int, string>
    {
        [0x28] = "回车 Enter",
        [0x29] = "Esc",
        [0x2a] = "退格 Backspace",
        [0x2b] = "Tab",
        [0x2c] = "空格 Space",
        [0x2d] = "减号 -",
        [0x2e] = "等号 =",
        [0x2f] = "[",
        [0x30] = "]",
        [0x31] = "反斜杠 \\",
        [0x33] = "分号 ;",
        [0x34] = "引号 '",
        [0x35] = "反引号 `",
        [0x36] = "逗号 ,",
        [0x37] = "句号 .",
        [0x38] = "斜杠 /",
        [0x39] = "大写锁定 CapsLock",
        [0x46] = "PrintScreen",
        [0x47] = "ScrollLock",
        [0x48] = "Pause",
        [0x49] = "Insert",
        [0x4a] = "Home",
        [0x4b] = "PageUp",
        [0x4c] = "Delete",
        [0x4d] = "End",
        [0x4e] = "PageDown",
        [0x4f] = "方向键 右",
        [0x50] = "方向键 左",
        [0x51] = "方向键 下",
        [0x52] = "方向键 上",
        [0x53] = "NumLock",
        [0x54] = "小键盘 /",
        [0x55] = "小键盘 *",
        [0x56] = "小键盘 -",
        [0x57] = "小键盘 +",
        [0x58] = "小键盘 Enter",
        [0x59] = "小键盘 1",
        [0x5a] = "小键盘 2",
        [0x5b] = "小键盘 3",
        [0x5c] = "小键盘 4",
        [0x5d] = "小键盘 5",
        [0x5e] = "小键盘 6",
        [0x5f] = "小键盘 7",
        [0x60] = "小键盘 8",
        [0x61] = "小键盘 9",
        [0x62] = "小键盘 0",
        [0x63] = "小键盘 .",
        [0x64] = "IntlBackslash",
        [0x65] = "菜单键",
        [0xe0] = "左 Ctrl",
        [0xe1] = "左 Shift",
        [0xe2] = "左 Alt",
        [0xe3] = "左 Win",
        [0xe4] = "右 Ctrl",
        [0xe5] = "右 Shift",
        [0xe6] = "右 Alt",
        [0xe7] = "右 Win",
    };

    public static string KeyboardLabelFromUsage(int usage)
    {
        if (KeyboardLabelOverrides.TryGetValue(usage, out var label))
        {
            return label;
        }

        if (usage >= 0x04 && usage <= 0x1d)
        {
            return ((char)('A' + usage - 0x04)).ToString();
        }

        if (usage >= 0x1e && usage <= 0x26)
        {
            return (usage - 0x1e + 1).ToString();
        }

        if (usage == 0x27)
        {
            return "0";
        }

        if (usage >= 0x3a && usage <= 0x45)
        {
            return $"F{usage - 0x39}";
        }

        if (usage >= 0x68 && usage <= 0x73)
        {
            return $"F{usage - 0x5b}";
        }

        return $"键码 0x{usage:X}";
    }

    public static int? KeyboardUsageFromCode(string code)
    {
        if (KeyboardUsageByCode.TryGetValue(code, out var direct))
        {
            return direct;
        }

        if (Regex.IsMatch(code, "^Key[A-Z]$"))
        {
            return 0x04 + code[3] - 'A';
        }

        if (Regex.IsMatch(code, "^Digit[0-9]$"))
        {
            var digit = code[5] - '0';
            return digit == 0 ? 0x27 : 0x1e + digit - 1;
        }

        if (Regex.IsMatch(code, "^Numpad[0-9]$"))
        {
            var digit = code[6] - '0';
            return digit == 0 ? 0x62 : 0x59 + digit - 1;
        }

        var fn = Regex.Match(code, "^F([1-9]|1[0-9]|2[0-4])$");
        if (fn.Success)
        {
            var index = int.Parse(fn.Groups[1].Value);
            return index <= 12 ? 0x3a + index - 1 : 0x68 + index - 13;
        }

        return null;
    }

    public static readonly IReadOnlyList<KeyboardKeyChoice> KeyboardKeyChoices = BuildKeyboardKeyChoices();

    private static List<KeyboardKeyChoice> BuildKeyboardKeyChoices()
    {
        var groups = new (string Group, string[] Codes, string[] Names)[]
        {
            ("字母", "ABCDEFGHIJKLMNOPQRSTUVWXYZ".Select(letter => $"Key{letter}").ToArray(), "ABCDEFGHIJKLMNOPQRSTUVWXYZ".Select(c => c.ToString()).ToArray()),
            ("数字", ["Digit1", "Digit2", "Digit3", "Digit4", "Digit5", "Digit6", "Digit7", "Digit8", "Digit9", "Digit0"], ["1", "2", "3", "4", "5", "6", "7", "8", "9", "0"]),
            ("常用控制键", ["Enter", "Escape", "Backspace", "Tab", "Space", "CapsLock", "Minus", "Equal", "Comma", "Period", "Slash", "Semicolon", "Quote", "BracketLeft", "BracketRight", "Backslash", "Backquote"], []),
            ("功能键 F1-F12", Enumerable.Range(1, 12).Select(index => $"F{index}").ToArray(), Enumerable.Range(1, 12).Select(index => $"F{index}").ToArray()),
            ("编辑与方向键", ["Insert", "Home", "PageUp", "Delete", "End", "PageDown", "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight"], []),
            ("小键盘", ["Numpad0", "Numpad1", "Numpad2", "Numpad3", "Numpad4", "Numpad5", "Numpad6", "Numpad7", "Numpad8", "Numpad9", "NumpadAdd", "NumpadSubtract", "NumpadMultiply", "NumpadDivide", "NumpadDecimal", "NumpadEnter"], []),
            ("修饰键", ["ControlLeft", "ShiftLeft", "AltLeft", "MetaLeft", "ControlRight", "ShiftRight", "AltRight", "MetaRight"], []),
        };

        var choices = new List<KeyboardKeyChoice>();
        foreach (var (group, codes, names) in groups)
        {
            for (var index = 0; index < codes.Length; index++)
            {
                var usage = KeyboardUsageFromCode(codes[index])
                    ?? throw new InvalidOperationException($"键盘映射缺少 {codes[index]}");
                var label = index < names.Length ? names[index] : KeyboardLabelFromUsage(usage);
                choices.Add(new KeyboardKeyChoice(usage, label, group));
            }
        }

        return choices;
    }

    public static readonly IReadOnlyList<MouseMacroButtonChoice> MouseMacroButtons =
    [
        new(1, "鼠标左键"),
        new(4, "鼠标中键"),
        new(2, "鼠标右键"),
        new(8, "鼠标后侧键"),
        new(16, "鼠标前侧键"),
    ];

    public static string MouseMacroButtonLabel(int code)
        => MouseMacroButtons.FirstOrDefault(button => button.Code == code)?.Label ?? $"鼠标键码 {code}";
}
