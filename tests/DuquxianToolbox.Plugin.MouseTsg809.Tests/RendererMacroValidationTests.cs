using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>移植自 tests/renderer-macro-validation.test.ts。</summary>
public class RendererMacroValidationTests
{
    private static MacroStep KeyboardStep(int delayMs = 0) => new()
    {
        Id = "keyboard",
        Kind = MacroStepKind.Keyboard,
        Code = 0x04,
        Down = true,
        DelayMs = delayMs,
        Label = "A",
    };

    private static MacroStep MouseStep(int code = 1, int delayMs = 0, bool down = true) => new()
    {
        Id = $"mouse-{code}",
        Kind = MacroStepKind.Mouse,
        Code = code,
        Down = down,
        DelayMs = delayMs,
        Label = "鼠标",
    };

    private static MacroStep DelayStep(int delayMs) => new()
    {
        Id = $"delay-{delayMs}",
        Kind = MacroStepKind.Delay,
        Code = 0,
        Down = false,
        DelayMs = delayMs,
        Label = $"延时 {delayMs} ms",
    };

    private static MouseMacro Macro(string title, params MacroStep[] steps)
        => new() { Id = $"macro-{title}", Title = title, Steps = [.. steps] };

    private static MouseProfile ProfileWith(params MouseMacro[] macros)
    {
        var profile = TsgTestHelpers.CloneDefaultProfile();
        profile.Macros = [.. macros];
        return profile;
    }

    private static List<string> ValidateRendererProfile(MouseProfile profile, string model)
        => TsgMacroUtils.ValidateProfile(profile, model == "3395" ? Tsg809Model.M3395 : Tsg809Model.M3311);

    private static List<string> ValidateProtocolProfile(MouseProfile profile)
        => TsgProtocol.ValidateProfile(profile);

    [Fact]
    public void RoundTripsF1ToF24WithTheCorrectHidUsagesAndLabels()
    {
        for (var index = 1; index <= 24; index++)
        {
            var expectedUsage = index <= 12 ? 0x3a + index - 1 : 0x68 + index - 13;
            var usage = TsgKeycodes.KeyboardUsageFromCode($"F{index}");
            Assert.Equal(expectedUsage, usage);
            Assert.Equal($"F{index}", TsgKeycodes.KeyboardLabelFromUsage(usage!.Value));
        }

        Assert.Equal("F13", TsgKeycodes.KeyboardLabelFromUsage(0x68));
        Assert.Equal("F24", TsgKeycodes.KeyboardLabelFromUsage(0x73));
    }

    [Fact]
    public void AcceptsTheDefaultProfile()
    {
        Assert.Empty(ValidateRendererProfile(ProfileWith(), "3395"));
        Assert.Empty(ValidateRendererProfile(ProfileWith(), "3311"));
    }

    [Fact]
    public void RejectsALeadingDelayStepBeforeAnyAction()
    {
        var profile = ProfileWith(Macro("前置延时", DelayStep(10)));
        var errors = ValidateRendererProfile(profile, "3395");
        Assert.Contains(errors, item => item.Contains("第 1 个宏的第一步不能是延时步骤"));
    }

    [Fact]
    public void AcceptsDelayStepsWithinTheMerged65535MsLimit()
    {
        var profile = ProfileWith(Macro("合法", KeyboardStep(0), DelayStep(60000), DelayStep(5535)));
        Assert.Empty(ValidateRendererProfile(profile, "3395"));
        Assert.Empty(ValidateProtocolProfile(profile));
    }

    [Fact]
    public void ReportsMergedDelaysOver65535MsInsteadOfClamping()
    {
        var profile = ProfileWith(Macro("超限", KeyboardStep(60000), DelayStep(60000)));
        var rendererErrors = ValidateRendererProfile(profile, "3395");
        Assert.Contains(rendererErrors, item => item.Contains("连续延时合计超过 65535 毫秒"));
        var protocolErrors = ValidateProtocolProfile(profile);
        Assert.Contains(protocolErrors, item => item.Contains("连续延时合计超过 65535 毫秒"));
        var error = Assert.Throws<Tsg809Exception>(() => TsgProtocol.SerializeMacroStorage(profile.Macros));
        Assert.Contains("连续延时合计超过 65535 毫秒", error.Message);
    }

    [Fact]
    public void ResetsTheMergedDelayBudgetWhenANewActionStartsARecord()
    {
        var profile = ProfileWith(Macro(
            "多段",
            MouseStep(1, 60000, true),
            DelayStep(5000),
            MouseStep(1, 60000, false),
            DelayStep(5000)));
        Assert.Empty(ValidateRendererProfile(profile, "3395"));
        Assert.Empty(ValidateProtocolProfile(profile));
    }

    [Fact]
    public void ValidatesActionStepDelayBoundsInTheRenderer()
    {
        var profile = ProfileWith(Macro("动作延时", KeyboardStep(60001)));
        var errors = ValidateRendererProfile(profile, "3395");
        Assert.Contains(errors, item => item.Contains("延时需在 0–60000 毫秒之间"));
    }

    [Fact]
    public void ReportsMacroStorageOver4096BytesDuringRendererValidation()
    {
        var steps = Enumerable.Range(0, TsgMacroUtils.MaxMacroSteps)
            .Select(index => MouseStep(index % 2 == 0 ? 1 : 2, 2))
            .ToArray();
        var macros = Enumerable.Range(0, 11)
            .Select(index => new MouseMacro
            {
                Id = $"capacity-{index}",
                Title = $"容量宏{index}",
                Steps = [.. steps],
            })
            .ToArray();

        var errors = ValidateRendererProfile(ProfileWith(macros), "3395");
        var error = Assert.Single(errors);
        Assert.Contains("存储上限", error);

        // 10 macros × 100 steps × 4 bytes + 68 header bytes = 4068 <= 4096.
        Assert.Empty(ValidateRendererProfile(ProfileWith(macros.Take(10).ToArray()), "3395"));
    }

    [Fact]
    public void ReportsBindingErrorsWithPhysicalButtonNames()
    {
        var profile = ProfileWith();
        profile.Bindings[4] = new KeyBinding
        {
            Index = 4,
            ActionId = "macro:missing",
            Type = 112,
            Code1 = 0,
            Code2 = 0,
            Code3 = 0,
            Label = "缺失宏",
            MacroId = "missing",
        };

        var rendererErrors = ValidateRendererProfile(profile, "3395");
        Assert.Contains("左侧键 2 绑定的宏不存在", rendererErrors);
        Assert.DoesNotContain(rendererErrors, item => item.Contains("槽位") || item.Contains("按键 5"));

        var protocolErrors = ValidateProtocolProfile(profile);
        Assert.Contains("左侧键 2 绑定的宏不存在", protocolErrors);
        Assert.DoesNotContain(protocolErrors, item => item.Contains("槽位"));
    }
}
