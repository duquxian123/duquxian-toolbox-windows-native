using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>移植自 tests/main-profile-compare.test.ts。</summary>
public class MainProfileCompareTests
{
    private static KeyBinding MacroBinding(string macroId)
        => TsgTestHelpers.Binding(0, $"macro:{macroId}", 112, 0, 0, 0, "宏", macroId);

    [Fact]
    public void ComparesMacroBindingsByDeviceValuesInsteadOfLocalIds()
    {
        Assert.True(TsgProfileCompare.SameBindings([MacroBinding("local-a")], [MacroBinding("macro-1")]));
    }

    [Fact]
    public void StillDetectsAChangedDeviceBinding()
    {
        var changed = MacroBinding("macro-1");
        changed.Code1 = 1;
        Assert.False(TsgProfileCompare.SameBindings([MacroBinding("local-a")], [changed]));
    }

    [Fact]
    public void IgnoresSlot9DifferencesBecauseTheDeviceNeverReadsThatSlotBack()
    {
        var readback = TsgProtocol.CreateDefaultState().Profile;
        var target = readback.Clone();
        target.Bindings[8] = TsgTestHelpers.KeyboardABinding(8);

        Assert.Equal("mouse.light", readback.Bindings[8].ActionId);
        Assert.Equal(33, readback.Bindings[8].Type);
        Assert.Equal(170, readback.Bindings[8].Code1);
        Assert.True(TsgProfileCompare.SameBindings(target.Bindings, readback.Bindings));
        Assert.True(TsgProfileCompare.ProfilesEqual(target, readback));
    }

    [Fact]
    public void StillDetectsDifferencesInReliablyReadBackSlots()
    {
        var readback = TsgProtocol.CreateDefaultState().Profile;
        var changed5 = readback.Clone();
        changed5.Bindings[5] = TsgTestHelpers.KeyboardABinding(5);
        var changed7 = readback.Clone();
        changed7.Bindings[7] = TsgTestHelpers.KeyboardABinding(7);

        Assert.False(TsgProfileCompare.SameBindings(readback.Bindings, changed5.Bindings));
        Assert.False(TsgProfileCompare.ProfilesEqual(readback, changed5));
        Assert.False(TsgProfileCompare.SameBindings(readback.Bindings, changed7.Bindings));
        Assert.False(TsgProfileCompare.ProfilesEqual(readback, changed7));
    }

    [Fact]
    public void IgnoresLocalOnlyMacrosWhenComparingDeviceProfiles()
    {
        var baseline = TsgProtocol.CreateDefaultState().Profile;
        var withMacros = baseline.Clone();
        withMacros.Macros =
        [
            new MouseMacro
            {
                Id = "local-macro",
                Title = "本地宏",
                Steps = [TsgTestHelpers.KeyboardStep("step-1", 4, true, 2, "A")],
            },
        ];
        Assert.True(TsgProfileCompare.ProfilesEqual(baseline, withMacros));

        var changedDpiIndex = baseline.Clone();
        changedDpiIndex.Config.DpiIndex = 5;
        Assert.False(TsgProfileCompare.ProfilesEqual(baseline, changedDpiIndex));
    }
}
