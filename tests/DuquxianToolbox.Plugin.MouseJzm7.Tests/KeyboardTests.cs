namespace DuquxianToolbox.Plugin.MouseJzm7.Tests;

/// <summary>移植自 tests/keyboard.test.ts。</summary>
public class KeyboardTests
{
    [Fact]
    public void ParsesAModifiedShortcut()
    {
        Assert.Equal(new KeyBindingResult("05011A", "Ctrl+W"), KeyboardMap.ShortcutFromText("Ctrl+W"));
    }

    [Fact]
    public void CapturesAShortcutDirectlyFromAKeyboardEvent()
    {
        var result = KeyboardMap.BindingFromKeyboardEvent(new KeyboardEventData
        {
            Code = "KeyW",
            Key = "w",
            KeyCode = 87,
            CtrlKey = true,
            ShiftKey = false,
            AltKey = false,
            MetaKey = false,
        });

        Assert.Equal(new KeyBindingResult("05011A", "Ctrl+W"), result);
    }

    [Fact]
    public void EncodesAMacroKeyWithLittleEndianDelay()
    {
        Assert.Equal(new byte[] { 0x00, 0x89, 0x00, 0x00, 0x00 }, KeyboardMap.MacroCode(70, true, 0));
        Assert.Equal(new byte[] { 0x00, 0x09, 0x00, 0x1e, 0x00 }, KeyboardMap.MacroCode(70, false, 30));
    }

    [Fact]
    public void SetsTheDownFlagOnTheThirdByteForSpecialModifierKeys()
    {
        Assert.Equal(new byte[] { 0x01, 0x40, 0x80, 0x32, 0x00 }, KeyboardMap.MacroCode(165, true, 50));
        Assert.Equal(new byte[] { 0x01, 0x40, 0x00, 0x05, 0x00 }, KeyboardMap.MacroCode(165, false, 5));
    }

    [Fact]
    public void ImportsTheLegacyMacroTextFormat()
    {
        var step = KeyboardMap.ParseLegacyMacroStep("63931738628514 57ms  ↓ G 71");

        Assert.NotNull(step);
        Assert.Equal(57, step!.DelayMs);
        Assert.True(step.Down);
        Assert.Equal("G", step.Label);
        Assert.Equal(71, step.WindowsKeyCode);
    }
}
