using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>
/// 覆盖渲染层编辑辅助中新增的“把当前本地宏合并进设备基线”（用于“放弃改动恢复基线”与“恢复设备基线”）。
/// 回归场景：应用失败后点“恢复设备基线”不能把旧基线里的旧宏写回鼠标。
/// </summary>
public class MacroUtilsTests
{
    private static KeyBinding MacroBinding(int index, string macroId, int slot) => new()
    {
        Index = index,
        ActionId = $"macro:{macroId}",
        Type = 112,
        Code1 = slot,
        Code2 = 0,
        Code3 = 0,
        Label = $"宏：{macroId}",
        MacroId = macroId,
    };

    [Fact]
    public void ReplacesBaselineMacrosWithCurrentLocalMacrosAndSyncsMacroBindingSlots()
    {
        var baseline = TsgTestHelpers.CloneDefaultProfile();
        baseline.Name = "设备基线";
        baseline.Config.LightMode = 3;
        baseline.Macros =
        [
            TsgTestHelpers.Macro("deleted", "已删除的旧宏", TsgTestHelpers.KeyboardStep("old-1", 4, true)),
            TsgTestHelpers.Macro("second", "第二", TsgTestHelpers.KeyboardStep("old-2", 5, true)),
        ];
        baseline.Bindings[2] = MacroBinding(2, "deleted", 0);
        baseline.Bindings[3] = MacroBinding(3, "second", 1);

        var currentMacros = new List<MouseMacro>
        {
            TsgTestHelpers.Macro("second", "第二", TsgTestHelpers.KeyboardStep("new-1", 6, true, 5)),
            TsgTestHelpers.Macro("third", "第三", TsgTestHelpers.KeyboardStep("new-2", 7, true, 10)),
        };

        var merged = TsgMacroUtils.MergeCurrentMacrosIntoBaseline(baseline, currentMacros);

        Assert.Equal("main", merged.Id);
        Assert.Equal("设备基线", merged.Name);
        Assert.Equal(TsgJson.Serialize(baseline.Config), TsgJson.Serialize(merged.Config));

        // 当前本地宏（含新步骤）原样合并，且是克隆而不是引用。
        Assert.Equal(TsgJson.Serialize(currentMacros), TsgJson.Serialize(merged.Macros));
        merged.Macros[0].Title = "改名";
        Assert.Equal("第二", currentMacros[0].Title);

        // 基线绑定了已删除的宏：回退为“禁用”。
        var deletedSlot = merged.Bindings[2];
        Assert.Equal("mouse.disabled", deletedSlot.ActionId);
        Assert.Equal(32, deletedSlot.Type);
        Assert.Equal(0, deletedSlot.Code1);
        Assert.Equal(0, deletedSlot.Code2);
        Assert.Equal(0, deletedSlot.Code3);
        Assert.Equal("禁用", deletedSlot.Label);
        Assert.Null(deletedSlot.MacroId);

        // 仍存在的宏：槽位按当前宏顺序重新同步（“第二”从槽位 1 变成槽位 0）。
        var secondSlot = merged.Bindings[3];
        Assert.Equal("macro:second", secondSlot.ActionId);
        Assert.Equal(112, secondSlot.Type);
        Assert.Equal(0, secondSlot.Code1);
        Assert.Equal(0, secondSlot.Code2);
        Assert.Equal(0, secondSlot.Code3);
        Assert.Equal("second", secondSlot.MacroId);

        // 其余按键保持基线内容。
        Assert.Equal("mouse.left", merged.Bindings[0].ActionId);
        Assert.Equal("mouse.light", merged.Bindings[8].ActionId);
        Assert.Empty(TsgMacroUtils.ValidateProfile(merged, Tsg809Model.M3395));
    }

    [Fact]
    public void AddsNewLocalMacroBindingsWithoutChangingUnrelatedBaselineBindings()
    {
        var baseline = TsgTestHelpers.CloneDefaultProfile();
        var currentMacros = new List<MouseMacro>
        {
            TsgTestHelpers.Macro("fresh", "新宏", TsgTestHelpers.MouseStep("s1", 1, true, 2)),
        };

        var merged = TsgMacroUtils.MergeCurrentMacrosIntoBaseline(baseline, currentMacros);

        Assert.Equal(TsgJson.Serialize(baseline.Bindings), TsgJson.Serialize(merged.Bindings));
        Assert.Equal("fresh", Assert.Single(merged.Macros).Id);
        Assert.Empty(TsgMacroUtils.ValidateProfile(merged, Tsg809Model.M3311));
    }
}
