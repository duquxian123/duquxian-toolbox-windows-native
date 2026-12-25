using System.Text.Json;

namespace DuquxianToolbox.Plugin.MouseJzm7.Tests;

/// <summary>移植自 tests/protocol.test.ts。</summary>
public class ProtocolTests
{
    private static MacroStep Step(int delayMs, bool down, string label, int keyCode)
        => new() { DelayMs = delayMs, Down = down, Label = label, WindowsKeyCode = keyCode };

    [Fact]
    public void BuildsTheOriginalPerformanceCommandOrder()
    {
        var profile = Jzm7Protocol.CreateDefaultProfile(1);
        var plan = Jzm7Protocol.BuildPerformancePlan(profile);

        Assert.Equal(new[] { "DPI", "LOD", "防抖", "轮询率" }, plan.Select(command => command.Label).ToArray());
        Assert.Equal(
            "012E442C0308001000200030004000640000000001020304050607FF0000FFFF000000FF00FF0000FFFF3815FB000000",
            Convert.ToHexString(plan[0].Payload!));
        Assert.Equal(new byte[] { 0x01, 0x03, 0x4c, 0x03, 0x01 }, plan[1].Payload);
        Assert.Equal(new byte[] { 0x01, 0x03, 0x4e, 0x03, 0x04 }, plan[2].Payload);
        Assert.Equal(new byte[] { 0x01, 0x03, 0x40, 0x03, 0x03 }, plan[3].Payload);
    }

    [Fact]
    public void MapsAMacroToADedicatedKeySlotBeforeTheRemainingButtons()
    {
        var profile = Jzm7Protocol.CreateDefaultProfile(1);
        profile.Macros = new List<MouseMacro>
        {
            new()
            {
                Id = "macro-1",
                Title = "F",
                Steps = new List<MacroStep> { Step(0, true, "F", 70), Step(30, false, "F", 70) },
                LoopCount = 0,
            },
        };
        var key5 = profile.Bindings[MouseButtonIds.Key5];
        key5.Code = "100077";
        key5.Title = "F";
        key5.MacroId = "macro-1";
        key5.MacroLoopCount = "0";

        var plan = Jzm7Protocol.BuildButtonPlan(profile);

        Assert.Equal("keymap", plan[0].Type);
        Assert.Equal(4, plan[0].Index);
        Assert.Equal(new byte[] { 0xff, 0xff, 0xff, 0x00, 0x00 }, plan[0].Code);

        Assert.Equal("macro", plan[1].Type);
        Assert.Equal(0, plan[1].Index);
        Assert.Equal(0, plan[1].Offset);
        Assert.Equal(10, plan[1].Total);
        Assert.Equal(
            new byte[]
            {
                0x00, 0x89, 0x00, 0x00, 0x00,
                0x00, 0x09, 0x00, 0x1e, 0x00,
            },
            plan[1].Code);

        Assert.Equal("keymap", plan[2].Type);
        Assert.Equal(5, plan[2].Index);
        Assert.Equal(new byte[] { 0x10, 0x00, 0x77, 0x00, 0x00 }, plan[2].Code);
    }

    [Fact]
    public void KeepsApplyOrderingDeterministicAndRejectsMalformedValues()
    {
        using var doc = JsonDocument.Parse(
            """{"name":"  Side keys  ","rateIndex":99,"dpiIndex":2,"sensitivities":[{"level":1,"value":20,"color":"red"}]}""");
        var profile = Jzm7Protocol.SanitizeProfile(doc.RootElement, Jzm7Protocol.CreateDefaultProfile(2));

        Assert.Equal("Side keys", profile.Name);
        Assert.Equal(3, profile.RateIndex);
        Assert.Equal(100, profile.Sensitivities[0].Value);
        Assert.Equal("#FF0000", profile.Sensitivities[0].Color);
        Assert.Equal(
            new[] { "vendor", "vendor", "vendor", "vendor", "keymap", "keymap" },
            Jzm7Protocol.BuildApplyPlan(profile).Select(command => command.Type).ToArray());
    }

    [Fact]
    public void WritesSetKeymapWithoutAnExtraLengthByte()
    {
        var frame = Jzm7Wire.EncodeCommandFrame(new DeviceCommand
        {
            Type = "keymap",
            Label = "macro slot",
            Index = 5,
            Code = new byte[] { 0x10, 0x00, 0x77, 0x00, 0x00 },
        });

        Assert.Equal(new byte[] { 0xa0, 0x48, 0x05, 0x10, 0x00, 0x77, 0x00, 0x00 }, frame);
    }

    [Fact]
    public void WritesSetMacroWithOneByteOffsetAndLengthFields()
    {
        var frame = Jzm7Wire.EncodeCommandFrame(new DeviceCommand
        {
            Type = "macro",
            Label = "macro",
            Index = 0,
            Offset = 0,
            Total = 20,
            Code = new byte[] { 0x01, 0x40, 0x80, 0x32, 0x00 },
        });

        Assert.Equal(new byte[] { 0xa0, 0x4a, 0x00, 0x00, 0x14, 0x01, 0x40, 0x80, 0x32, 0x00 }, frame);
    }

    [Fact]
    public void EncodesRightAltSpaceWithTheModifierDownFlagOnByteThree()
    {
        var encoded = Jzm7Protocol.EncodeMacro(new MouseMacro
        {
            Id = "alt-space",
            Title = "右Alt+Space",
            Steps = new List<MacroStep>
            {
                Step(50, true, "RightAlt", 165),
                Step(50, true, "Space", 32),
                Step(50, false, "Space", 32),
                Step(5, false, "RightAlt", 165),
            },
            LoopCount = 0,
        });

        Assert.Equal(
            new byte[]
            {
                0x01, 0x40, 0x80, 0x32, 0x00,
                0x00, 0xac, 0x00, 0x32, 0x00,
                0x00, 0x2c, 0x00, 0x32, 0x00,
                0x01, 0x40, 0x00, 0x05, 0x00,
            },
            encoded);
    }

    [Fact]
    public void UsesADirectShortcutForASimpleModifierChordMacro()
    {
        var shortcut = Jzm7Protocol.MacroAsShortcut(new MouseMacro
        {
            Id = "alt-space",
            Title = "右Alt+Space",
            Steps = new List<MacroStep>
            {
                Step(0, true, "RightAlt", 165),
                Step(0, true, "Space", 32),
                Step(0, false, "Space", 32),
                Step(0, false, "RightAlt", 165),
            },
            LoopCount = 0,
        });

        Assert.Equal("05402C", shortcut);
    }

    [Fact]
    public void RejectsOnlyMacrosUsedBySideKeysAbove255EncodedBytes()
    {
        var profile = Jzm7Protocol.CreateDefaultProfile(1);
        var macro = new MouseMacro
        {
            Id = "long",
            Title = "长宏",
            Steps = Enumerable.Range(0, 51)
                .Select(index => Step(index, index % 2 == 0, "G", 71))
                .ToList(),
            LoopCount = 0,
        };
        profile.Macros = new List<MouseMacro> { macro };
        var key4 = profile.Bindings[MouseButtonIds.Key4];
        key4.Code = "100077";
        key4.Title = macro.Title;
        key4.MacroId = macro.Id;

        Assert.Empty(Jzm7Protocol.ValidateProfileForApply(profile));

        profile.Macros[0].Steps.Add(Step(0, true, "G", 71));
        Assert.Single(Jzm7Protocol.ValidateProfileForApply(profile));

        key4.Code = "ffffff";
        key4.MacroId = "";
        Assert.Empty(Jzm7Protocol.ValidateProfileForApply(profile));
    }
}
