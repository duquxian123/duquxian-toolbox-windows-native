using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

/// <summary>「映射到」下拉框的一项类型。</summary>
public enum BindingChoiceKind
{
    /// <summary>不可选的占位 / 提示文字。</summary>
    Placeholder,

    /// <summary>不可选的分组标题。</summary>
    Header,

    /// <summary>可绑定的动作（TsgActions）。</summary>
    Action,

    /// <summary>可绑定的宏（item id 为 macro:{Id}）。</summary>
    Macro,
}

/// <summary>「映射到」下拉框的一项。</summary>
public sealed record BindingChoice(string Id, string Text, BindingChoiceKind Kind)
{
    public bool IsPlaceholder => Kind == BindingChoiceKind.Placeholder;

    public bool IsHeader => Kind == BindingChoiceKind.Header;

    public bool IsSelectable => Kind is BindingChoiceKind.Action or BindingChoiceKind.Macro;

    public override string ToString() => Text;
}

/// <summary>
/// 「按键映射」右侧详情下拉框的数据：全部动作按 鼠标 → 键盘 → 多媒体 → 系统 → 宏 分组列在同一个列表里。
/// 分组标题与占位文字不可选；宏项 id 为 macro:{宏 Id}，与 TsgMacroUtils.SelectionLabel 一致。
/// </summary>
public static class TsgBindingChoices
{
    public const string MissingMacroId = "__missing__";
    public const string CurrentUnknownId = "__current__";
    public const string MacroGroup = "宏";
    public const string PlaceholderText = "选择动作…";
    public const string NoMacrosHint = "还没有宏，先到「宏」页新建";

    public static readonly IReadOnlyList<string> GroupOrder = ["鼠标", "键盘", "多媒体", "系统", MacroGroup];

    public static List<BindingChoice> Build(MouseProfile profile, KeyBinding binding)
    {
        var label = TsgMacroUtils.CurrentLabel(binding, profile.Macros);
        var missingMacro = label.IsMacro && label.MissingMacro;
        var items = new List<BindingChoice>
        {
            missingMacro
                ? new BindingChoice(MissingMacroId, "宏（已不存在）", BindingChoiceKind.Placeholder)
                : new BindingChoice("", PlaceholderText, BindingChoiceKind.Placeholder),
        };

        // 设备里的自定义 / 未知动作（不在动作表里）：单独放一项不可选的“当前动作”占位，
        // 让唯一的详情下拉框也能显示它，而不是只显示「选择动作…」。
        if (!missingMacro && TsgActions.FindById(TsgMacroUtils.SelectionLabel(binding)) is null)
        {
            var currentText = string.IsNullOrWhiteSpace(label.Label) ? "设备原动作" : label.Label.Trim();
            items.Add(new BindingChoice(CurrentUnknownId, $"当前：{currentText}（保持原样）", BindingChoiceKind.Placeholder));
        }

        foreach (var group in GroupOrder)
        {
            items.Add(new BindingChoice("", group, BindingChoiceKind.Header));
            if (group == MacroGroup)
            {
                if (profile.Macros.Count == 0)
                {
                    items.Add(new BindingChoice("", NoMacrosHint, BindingChoiceKind.Placeholder));
                }

                foreach (var macro in profile.Macros)
                {
                    var title = string.IsNullOrWhiteSpace(macro.Title) ? "未命名宏" : macro.Title.Trim();
                    items.Add(new BindingChoice($"macro:{macro.Id}", $"宏：{title}", BindingChoiceKind.Macro));
                }

                continue;
            }

            foreach (var action in TsgActions.InGroup(group))
            {
                items.Add(new BindingChoice(action.Id, action.Label, BindingChoiceKind.Action));
            }
        }

        return items;
    }

    /// <summary>当前绑定在列表中的下标：优先匹配动作或宏项；已不存在的宏落在开头占位项；未知动作落在“当前：…（保持原样）”占位项。</summary>
    public static int SelectedIndex(IReadOnlyList<BindingChoice> items, KeyBinding binding)
    {
        var selectedId = TsgMacroUtils.SelectionLabel(binding);
        for (var index = 0; index < items.Count; index++)
        {
            if (items[index].IsSelectable && items[index].Id == selectedId)
            {
                return index;
            }
        }

        for (var index = 0; index < items.Count; index++)
        {
            if (items[index].Id == CurrentUnknownId)
            {
                return index;
            }
        }

        return 0;
    }

    /// <summary>把一次选择应用到指定按键，返回更新后的该按键绑定；不可选项或找不到目标时返回 null。</summary>
    public static KeyBinding? Apply(MouseProfile profile, int bindingIndex, BindingChoice choice)
    {
        if (!choice.IsSelectable)
        {
            return null;
        }

        var binding = profile.Bindings.FirstOrDefault(item => item.Index == bindingIndex);
        if (binding is null)
        {
            return null;
        }

        BindingPatch patch;
        if (choice.Kind == BindingChoiceKind.Macro)
        {
            var macroId = choice.Id.StartsWith("macro:", StringComparison.Ordinal) ? choice.Id["macro:".Length..] : "";
            var slot = profile.Macros.FindIndex(macro => macro.Id == macroId);
            if (slot < 0)
            {
                return null;
            }

            patch = TsgMacroUtils.PatchForMacro(profile.Macros[slot], slot);
        }
        else
        {
            var action = TsgActions.FindById(choice.Id);
            if (action is null)
            {
                return null;
            }

            patch = TsgMacroUtils.PatchForAction(action);
        }

        var next = TsgMacroUtils.ApplyBindingPatch(binding, patch);
        var replaced = profile.Bindings
            .Select(item => item.Index == next.Index ? next : item)
            .ToList();
        profile.Bindings = TsgMacroUtils.SyncMacroBindingSlots(replaced, profile.Macros);
        return profile.Bindings.FirstOrDefault(item => item.Index == bindingIndex);
    }
}
