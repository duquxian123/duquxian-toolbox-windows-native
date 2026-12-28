using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>
/// 「按键映射」详情里唯一的动作下拉框：全部动作按 鼠标 → 键盘 → 多媒体 → 系统 → 宏 分组，
/// 分组标题不可选、当前绑定预选中、动作与宏都能通过同一个列表应用。
/// </summary>
public class BindingChoicesTests
{
    private static readonly string[] ExpectedHeaders = ["鼠标", "键盘", "多媒体", "系统", "宏"];

    private static MouseProfile ProfileWithMacros()
    {
        var profile = TsgTestHelpers.CloneDefaultProfile();
        profile.Macros =
        [
            TsgTestHelpers.Macro("macro-a", "连发", TsgTestHelpers.KeyboardStep("s1", 4, true)),
            TsgTestHelpers.Macro("macro-b", "   ", TsgTestHelpers.KeyboardStep("s2", 5, true)),
        ];
        return profile;
    }

    [Fact]
    public void ListsAllFiveGroupHeadersInOrderWithEveryActionAndMacro()
    {
        var profile = ProfileWithMacros();
        var items = TsgBindingChoices.Build(profile, profile.Bindings[1]);

        // 首项为不可选的占位。
        Assert.Equal(TsgBindingChoices.PlaceholderText, items[0].Text);
        Assert.Equal(BindingChoiceKind.Placeholder, items[0].Kind);
        Assert.False(items[0].IsSelectable);

        // 五个分组标题顺序固定且均不可选。
        var headers = items.Where(item => item.IsHeader).ToList();
        Assert.Equal(ExpectedHeaders, headers.Select(item => item.Text).ToArray());
        Assert.All(headers, header =>
        {
            Assert.Equal(BindingChoiceKind.Header, header.Kind);
            Assert.False(header.IsSelectable);
        });

        // 前四组：标题后紧跟 TsgActions.InGroup(group) 的全部动作，Id / 文案与动作表一致。
        for (var index = 0; index < 4; index++)
        {
            var group = ExpectedHeaders[index];
            var headerAt = items.FindIndex(item => item.IsHeader && item.Text == group);
            var expected = TsgActions.InGroup(group);
            Assert.True(expected.Count > 0);
            for (var offset = 0; offset < expected.Count; offset++)
            {
                var item = items[headerAt + 1 + offset];
                Assert.Equal(BindingChoiceKind.Action, item.Kind);
                Assert.Equal(expected[offset].Id, item.Id);
                Assert.Equal(expected[offset].Label, item.Text);
                Assert.True(item.IsSelectable);
            }

            // 组内最后一个动作之后就是下一组标题（不会混入其它类型）。
            Assert.True(items[headerAt + 1 + expected.Count].IsHeader);
        }

        // 宏组：每个宏一项，id 为 macro:{id}，文案为 宏：{title}。
        var macroHeaderAt = items.FindIndex(item => item.IsHeader && item.Text == TsgBindingChoices.MacroGroup);
        Assert.True(macroHeaderAt >= 0);
        var macroItems = items.Skip(macroHeaderAt + 1).ToList();
        Assert.Equal(2, macroItems.Count);
        Assert.Equal("macro:macro-a", macroItems[0].Id);
        Assert.Equal("宏：连发", macroItems[0].Text);
        Assert.Equal(BindingChoiceKind.Macro, macroItems[0].Kind);
        Assert.True(macroItems[0].IsSelectable);
        Assert.Equal("macro:macro-b", macroItems[1].Id);
        Assert.Equal("宏：未命名宏", macroItems[1].Text);
    }

    [Fact]
    public void NoMacrosShowsDisabledHintUnderMacroHeader()
    {
        var profile = TsgTestHelpers.CloneDefaultProfile();
        var items = TsgBindingChoices.Build(profile, profile.Bindings[1]);

        var macroHeaderAt = items.FindIndex(item => item.IsHeader && item.Text == TsgBindingChoices.MacroGroup);
        Assert.True(macroHeaderAt >= 0);
        var hint = Assert.Single(items.Skip(macroHeaderAt + 1));
        Assert.Equal(TsgBindingChoices.NoMacrosHint, hint.Text);
        Assert.Equal(BindingChoiceKind.Placeholder, hint.Kind);
        Assert.False(hint.IsSelectable);
    }

    [Fact]
    public void SelectedIndexMatchesCurrentActionAndMacro()
    {
        var profile = ProfileWithMacros();
        var items = TsgBindingChoices.Build(profile, profile.Bindings[1]);

        // 动作绑定（默认鼠标右键）预选中对应的动作项。
        var mouseRight = TsgBindingChoices.SelectedIndex(items, profile.Bindings[1]);
        Assert.True(items[mouseRight].IsSelectable);
        Assert.Equal("mouse.right", items[mouseRight].Id);

        // 键盘动作项也能正确定位。
        var keyboardBinding = TsgTestHelpers.KeyboardABinding(3);
        var keyboardIndex = TsgBindingChoices.SelectedIndex(items, keyboardBinding);
        Assert.Equal("key.a", items[keyboardIndex].Id);

        // 宏绑定预选中对应的宏项。
        var macroBinding = TsgTestHelpers.Binding(3, "macro:macro-b", 112, 1, 0, 0, "宏", "macro-b");
        var macroIndex = TsgBindingChoices.SelectedIndex(items, macroBinding);
        Assert.Equal("macro:macro-b", items[macroIndex].Id);

        // 未知的设备原动作（自定义动作）：单独作为不可选的「当前：…（保持原样）」占位项显示，并被预选中。
        var unknown = TsgTestHelpers.Binding(3, "vendor.unknown", 240, 9, 9, 9, "厂商动作");
        var unknownItems = TsgBindingChoices.Build(profile, unknown);
        var unknownIndex = TsgBindingChoices.SelectedIndex(unknownItems, unknown);
        Assert.Equal(1, unknownIndex);
        Assert.Equal(TsgBindingChoices.CurrentUnknownId, unknownItems[unknownIndex].Id);
        Assert.Equal("当前：厂商动作（保持原样）", unknownItems[unknownIndex].Text);
        Assert.Equal(BindingChoiceKind.Placeholder, unknownItems[unknownIndex].Kind);
        Assert.False(unknownItems[unknownIndex].IsSelectable);
        Assert.Null(TsgBindingChoices.Apply(profile, 3, unknownItems[unknownIndex]));

        // 已知动作的列表里不会多出这个占位项。
        Assert.DoesNotContain(items, item => item.Id == TsgBindingChoices.CurrentUnknownId);

        // 原始 raw: 动作同样显示为当前动作。
        var raw = TsgTestHelpers.Binding(3, "raw:240:9:9:9", 240, 9, 9, 9, "自定义按键");
        var rawItems = TsgBindingChoices.Build(profile, raw);
        var rawIndex = TsgBindingChoices.SelectedIndex(rawItems, raw);
        Assert.Equal("当前：自定义按键（保持原样）", rawItems[rawIndex].Text);
    }

    [Fact]
    public void MissingMacroShowsPlaceholderAtTopAndFallsBackToIndexZero()
    {
        var profile = ProfileWithMacros();
        var missing = TsgTestHelpers.Binding(3, "macro:gone", 112, 0, 0, 0, "已删宏", "gone");

        var items = TsgBindingChoices.Build(profile, missing);
        Assert.Equal("宏（已不存在）", items[0].Text);
        Assert.Equal(BindingChoiceKind.Placeholder, items[0].Kind);
        Assert.False(items[0].IsSelectable);
        Assert.Equal(0, TsgBindingChoices.SelectedIndex(items, missing));

        // 其余分组与现有宏照常列出，可直接改绑其它动作。
        Assert.Equal(ExpectedHeaders, items.Where(item => item.IsHeader).Select(item => item.Text).ToArray());
        Assert.Contains(items, item => item.Kind == BindingChoiceKind.Macro && item.Id == "macro:macro-a");
    }

    [Fact]
    public void ApplyingAnActionBindsTheSameActionAndSelectionRoundTrips()
    {
        var profile = ProfileWithMacros();
        var bindingBefore = profile.Bindings[3].Clone();
        var untouchedBefore = profile.Bindings[0].ActionId;
        var items = TsgBindingChoices.Build(profile, bindingBefore);
        var choice = items.First(item => item.Kind == BindingChoiceKind.Action && item.Id == "keyboard.ctrlC");

        var applied = TsgBindingChoices.Apply(profile, 3, choice);

        Assert.NotNull(applied);
        var action = TsgActions.FindById("keyboard.ctrlC")!;
        Assert.Equal(action.Id, applied!.ActionId);
        Assert.Equal(action.Type, applied.Type);
        Assert.Equal(action.Code1, applied.Code1);
        Assert.Equal(action.Code2, applied.Code2);
        Assert.Equal(action.Code3, applied.Code3);
        Assert.Equal(action.Label, applied.Label);
        Assert.Null(applied.MacroId);

        // 只改动目标按键，其它按键保持不变。
        Assert.Equal(untouchedBefore, profile.Bindings[0].ActionId);
        var rebuilt = TsgBindingChoices.Build(profile, applied);
        Assert.Equal("keyboard.ctrlC", rebuilt[TsgBindingChoices.SelectedIndex(rebuilt, applied)].Id);
    }

    [Fact]
    public void ApplyingAMacroBindsTheMacroWithItsSlot()
    {
        var profile = ProfileWithMacros();
        var items = TsgBindingChoices.Build(profile, profile.Bindings[3]);
        var choice = items.First(item => item.Kind == BindingChoiceKind.Macro && item.Id == "macro:macro-b");

        var applied = TsgBindingChoices.Apply(profile, 3, choice);

        Assert.NotNull(applied);
        Assert.Equal("macro:macro-b", applied!.ActionId);
        Assert.Equal("macro-b", applied.MacroId);
        Assert.Equal(112, applied.Type);
        Assert.Equal(1, applied.Code1);
        Assert.Equal(0, applied.Code2);
        Assert.Equal(0, applied.Code3);

        var rebuilt = TsgBindingChoices.Build(profile, applied);
        Assert.Equal("macro:macro-b", rebuilt[TsgBindingChoices.SelectedIndex(rebuilt, applied)].Id);
    }

    [Fact]
    public void PlaceholderHeaderAndHintItemsDoNotApply()
    {
        var profile = ProfileWithMacros();
        var before = TsgJson.Serialize(profile);
        var items = TsgBindingChoices.Build(profile, profile.Bindings[3]);

        foreach (var item in items.Where(item => !item.IsSelectable))
        {
            Assert.Null(TsgBindingChoices.Apply(profile, 3, item));
        }

        Assert.Equal(before, TsgJson.Serialize(profile));
    }

    [Fact]
    public void EmptyMacroHintDoesNotApply()
    {
        var profile = TsgTestHelpers.CloneDefaultProfile();
        var items = TsgBindingChoices.Build(profile, profile.Bindings[3]);
        var hint = Assert.Single(items, item => item.Text == TsgBindingChoices.NoMacrosHint);
        Assert.Null(TsgBindingChoices.Apply(profile, 3, hint));
    }
}
