using System.Windows.Input;

namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>把 WPF 键盘事件转换为与旧版 KeyboardEvent 等价的数据（供按键录入与宏录制使用）。</summary>
internal static class WpfKeyboard
{
    public static Key ResolveKey(KeyEventArgs e) => e.Key == Key.System ? e.SystemKey : e.Key;

    public static KeyboardEventData FromKeyEvent(KeyEventArgs e)
    {
        var key = ResolveKey(e);
        var modifiers = Keyboard.Modifiers;
        return new KeyboardEventData
        {
            Code = ToDomCode(key),
            Key = KeyName(key),
            KeyCode = KeyInterop.VirtualKeyFromKey(key),
            Location = null,
            CtrlKey = modifiers.HasFlag(ModifierKeys.Control),
            ShiftKey = modifiers.HasFlag(ModifierKeys.Shift),
            AltKey = modifiers.HasFlag(ModifierKeys.Alt),
            MetaKey = modifiers.HasFlag(ModifierKeys.Windows),
        };
    }

    private static string KeyName(Key key) => key switch
    {
        Key.LeftShift or Key.RightShift => "Shift",
        Key.LeftCtrl or Key.RightCtrl => "Control",
        Key.LeftAlt or Key.RightAlt => "Alt",
        Key.LWin or Key.RWin => "Meta",
        _ => key.ToString(),
    };

    public static string ToDomCode(Key key)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            return "Key" + (char)('A' + (key - Key.A));
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            return "Digit" + (key - Key.D0);
        }

        if (key is >= Key.NumPad0 and <= Key.NumPad9)
        {
            return "Numpad" + (key - Key.NumPad0);
        }

        if (key is >= Key.F1 and <= Key.F24)
        {
            return "F" + (key - Key.F1 + 1);
        }

        return key switch
        {
            Key.Enter => "Enter",
            Key.Tab => "Tab",
            Key.Space => "Space",
            Key.Back => "Backspace",
            Key.Escape => "Escape",
            Key.Delete => "Delete",
            Key.Insert => "Insert",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Left => "ArrowLeft",
            Key.Up => "ArrowUp",
            Key.Right => "ArrowRight",
            Key.Down => "ArrowDown",
            Key.LeftShift => "ShiftLeft",
            Key.RightShift => "ShiftRight",
            Key.LeftCtrl => "ControlLeft",
            Key.RightCtrl => "ControlRight",
            Key.LeftAlt => "AltLeft",
            Key.RightAlt => "AltRight",
            Key.LWin => "MetaLeft",
            Key.RWin => "MetaRight",
            Key.OemMinus => "Minus",
            Key.OemPlus => "Equal",
            Key.OemOpenBrackets => "BracketLeft",
            Key.OemCloseBrackets => "BracketRight",
            Key.OemPipe => "Backslash",
            Key.OemSemicolon => "Semicolon",
            Key.OemQuotes => "Quote",
            Key.OemComma => "Comma",
            Key.OemPeriod => "Period",
            Key.OemQuestion => "Slash",
            Key.OemTilde => "Backquote",
            Key.Multiply => "NumpadMultiply",
            Key.Add => "NumpadAdd",
            Key.Subtract => "NumpadSubtract",
            Key.Decimal => "NumpadDecimal",
            Key.Divide => "NumpadDivide",
            Key.PrintScreen => "PrintScreen",
            Key.Pause => "Pause",
            Key.CapsLock => "CapsLock",
            Key.Scroll => "ScrollLock",
            Key.Apps => "ContextMenu",
            _ => key.ToString(),
        };
    }
}
