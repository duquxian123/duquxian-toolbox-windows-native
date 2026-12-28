using System.Globalization;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

/// <summary>把一条预设套到配置上的结果：实际替换的键数，以及因绑定的宏已不存在而跳过的按键下标（升序）。</summary>
public sealed record PresetApplyResult(int AppliedCount, IReadOnlyList<int> SkippedIndices);

/// <summary>
/// TSG809 按键预设（固定 3 个槽位）：每个预设保存 8 个可配置按键（Index 1..8，不含锁定的鼠标左键）的映射快照。
/// 预设允许包含宏绑定；套用时跳过已经删除的宏对应的按键，套完后按当前宏列表重新对齐宏槽位。
/// </summary>
public static class TsgPresets
{
    public const int SlotCount = 3;
    public const int MaxNameLength = 12;
    public const int FirstConfigurableIndex = 1;
    public const int LastConfigurableIndex = 8;

    public static readonly IReadOnlyList<string> DefaultNames = ["预设 1", "预设 2", "预设 3"];

    // ------------------------------------------------------------------ 名称与默认值

    public static string DefaultName(int slot)
        => slot >= 0 && slot < DefaultNames.Count ? DefaultNames[slot] : DefaultNames[0];

    /// <summary>修剪首尾空白；空名回退到槽位默认名；超过上限时按字素安全截断（不会把 emoji 等拆成半个代理项）。</summary>
    public static string NormalizeName(string? name, int slot)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0)
        {
            return DefaultName(slot);
        }

        if (trimmed.Length <= MaxNameLength)
        {
            return trimmed;
        }

        var info = new StringInfo(trimmed);
        return info.LengthInTextElements <= MaxNameLength
            ? trimmed
            : info.SubstringByTextElements(0, MaxNameLength);
    }

    public static List<MousePreset> CreateDefaults()
    {
        var defaults = DefaultBindingsByIndex();
        var presets = new List<MousePreset>(SlotCount);
        for (var slot = 0; slot < SlotCount; slot++)
        {
            presets.Add(CreateDefaultPreset(slot, defaults));
        }

        return presets;
    }

    private static MousePreset CreateDefaultPreset(int slot, IReadOnlyDictionary<int, KeyBinding> defaults)
        => new()
        {
            Name = DefaultName(slot),
            Bindings = BuildConfigurableBindings(null, defaults),
        };

    // ------------------------------------------------------------------ 归一化

    /// <summary>
    /// 归一化为正好 3 个预设：缺失槽位用默认预设补，多余丢弃，名称按槽位规则归一化，
    /// 每个预设的按键规范为恰好 Index 1..8 各一条（缺失补出厂默认，重复/越界/Index 0 剔除，按 1..8 顺序）。
    /// </summary>
    public static List<MousePreset> Normalize(IEnumerable<MousePreset>? presets)
    {
        var defaults = DefaultBindingsByIndex();
        var source = presets is null ? new List<MousePreset>() : presets.ToList();
        var result = new List<MousePreset>(SlotCount);
        for (var slot = 0; slot < SlotCount; slot++)
        {
            var preset = slot < source.Count ? source[slot] : null;
            if (preset is null)
            {
                result.Add(CreateDefaultPreset(slot, defaults));
                continue;
            }

            result.Add(new MousePreset
            {
                Name = NormalizeName(preset.Name, slot),
                Bindings = BuildConfigurableBindings(preset.Bindings, defaults),
            });
        }

        return result;
    }

    // ------------------------------------------------------------------ 快照与套用

    /// <summary>
    /// 从当前配置抓取一份预设快照：只取 Index 1..8（深拷贝，宏绑定字段 MacroId/ActionId/Type/Code 等原样保留），
    /// 不含锁定的鼠标左键。名称原样保留，由保存/读取时的 Normalize 统一归一化。
    /// </summary>
    public static MousePreset CaptureFromProfile(MouseProfile profile, string name)
    {
        var defaults = DefaultBindingsByIndex();
        return new MousePreset
        {
            Name = name ?? "",
            Bindings = BuildConfigurableBindings(profile?.Bindings, defaults),
        };
    }

    /// <summary>
    /// 把一条预设套用到配置上（只改内存里的 Bindings，不写盘、不改 Config/Macros）：
    /// 只处理 Index 1..8，鼠标左键与其他未知 Index 保持不动；
    /// 引用的宏在当前配置里已不存在的按键会跳过并保持原绑定，其余按键替换为预设内容，
    /// 最后按当前宏列表重新对齐宏槽位（Code1 等）。
    /// </summary>
    public static PresetApplyResult ApplyToProfile(MouseProfile profile, MousePreset preset)
    {
        if (profile is null || preset is null)
        {
            return new PresetApplyResult(0, Array.Empty<int>());
        }

        var bindings = profile.Bindings ?? [];
        var macros = profile.Macros ?? [];
        var byIndex = new Dictionary<int, KeyBinding>();
        if (preset.Bindings is not null)
        {
            foreach (var binding in preset.Bindings)
            {
                if (binding is null
                    || binding.Index < FirstConfigurableIndex
                    || binding.Index > LastConfigurableIndex
                    || byIndex.ContainsKey(binding.Index))
                {
                    continue;
                }

                byIndex.Add(binding.Index, binding);
            }
        }

        var appliedCount = 0;
        var skipped = new List<int>();
        for (var index = FirstConfigurableIndex; index <= LastConfigurableIndex; index++)
        {
            if (!byIndex.TryGetValue(index, out var source))
            {
                continue;
            }

            if (ReferencesMissingMacro(source, macros))
            {
                skipped.Add(index);
                continue;
            }

            var next = source.Clone();
            next.Index = index;
            // 防御未经 Normalize 的脏数据（字符串字段为 null）：界面 / 校验读取 ActionId、Label 时假定非空。
            next.ActionId ??= "";
            next.Label ??= "";
            if (string.IsNullOrWhiteSpace(next.MacroId) && TryExtractMacroId(next, out var macroId))
            {
                // 从 ActionId 前缀补齐 MacroId，保证后面 SyncMacroBindingSlots 能按当前宏顺序重新对齐槽位。
                next.MacroId = macroId;
            }

            ReplaceBinding(bindings, index, next);
            appliedCount++;
        }

        profile.Bindings = TsgMacroUtils.SyncMacroBindingSlots(bindings, macros);
        return new PresetApplyResult(appliedCount, skipped);
    }

    // ------------------------------------------------------------------ 内部辅助

    private static Dictionary<int, KeyBinding> DefaultBindingsByIndex()
    {
        var result = new Dictionary<int, KeyBinding>();
        foreach (var binding in TsgProtocol.CreateDefaultState().Profile.Bindings)
        {
            if (binding.Index >= FirstConfigurableIndex && binding.Index <= LastConfigurableIndex)
            {
                result[binding.Index] = binding;
            }
        }

        return result;
    }

    /// <summary>整理成恰好 Index 1..8 各一条（按 1..8 顺序），所有条目均为克隆。</summary>
    private static List<KeyBinding> BuildConfigurableBindings(
        IEnumerable<KeyBinding>? source,
        IReadOnlyDictionary<int, KeyBinding> defaults)
    {
        var byIndex = new Dictionary<int, KeyBinding>();
        if (source is not null)
        {
            foreach (var binding in source)
            {
                if (binding is null
                    || binding.Index < FirstConfigurableIndex
                    || binding.Index > LastConfigurableIndex
                    || byIndex.ContainsKey(binding.Index))
                {
                    continue;
                }

                byIndex.Add(binding.Index, binding);
            }
        }

        var result = new List<KeyBinding>(LastConfigurableIndex - FirstConfigurableIndex + 1);
        for (var index = FirstConfigurableIndex; index <= LastConfigurableIndex; index++)
        {
            var binding = byIndex.TryGetValue(index, out var found)
                ? found.Clone()
                : defaults[index].Clone();
            binding.Index = index;
            // 反序列化脏数据可能把字符串字段写成 null，这里统一兜底为空串，避免界面读取时出错。
            binding.ActionId ??= "";
            binding.Label ??= "";
            result.Add(binding);
        }

        return result;
    }

    private static bool TryExtractMacroId(KeyBinding binding, out string macroId)
    {
        if (!string.IsNullOrWhiteSpace(binding.MacroId))
        {
            macroId = binding.MacroId;
            return true;
        }

        var actionId = binding.ActionId ?? "";
        if (actionId.StartsWith("macro:", StringComparison.Ordinal))
        {
            var id = actionId["macro:".Length..];
            if (!string.IsNullOrWhiteSpace(id))
            {
                macroId = id;
                return true;
            }
        }

        macroId = "";
        return false;
    }

    private static bool ReferencesMissingMacro(KeyBinding binding, IReadOnlyList<MouseMacro> macros)
    {
        if (TryExtractMacroId(binding, out var macroId))
        {
            foreach (var macro in macros)
            {
                if (macro is not null && macro.Id == macroId)
                {
                    return false;
                }
            }

            return true;
        }

        if (binding.Type == 112)
        {
            // 取不到宏 Id 时退回按槽位下标判断：Code1 指向当前宏列表里存在的槽位才可绑定。
            return binding.Code1 < 0 || binding.Code1 >= macros.Count;
        }

        return false;
    }

    private static void ReplaceBinding(List<KeyBinding> bindings, int index, KeyBinding replacement)
    {
        for (var position = 0; position < bindings.Count; position++)
        {
            var existing = bindings[position];
            if (existing is not null && existing.Index == index)
            {
                bindings[position] = replacement;
                return;
            }
        }

        // 原配置里缺少该下标：按 Index 升序插入，保持按键列表顺序。
        var insertAt = bindings.Count;
        for (var position = 0; position < bindings.Count; position++)
        {
            var existing = bindings[position];
            if (existing is not null && existing.Index > index)
            {
                insertAt = position;
                break;
            }
        }

        bindings.Insert(insertAt, replacement);
    }
}
