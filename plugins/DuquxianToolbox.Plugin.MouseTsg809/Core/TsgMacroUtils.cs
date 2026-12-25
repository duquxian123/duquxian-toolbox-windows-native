using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

public sealed record CurrentLabelResult(string Label, bool IsMacro, bool MissingMacro);

public sealed class BindingPatch
{
    public string? ActionId { get; init; }
    public int? Type { get; init; }
    public int? Code1 { get; init; }
    public int? Code2 { get; init; }
    public int? Code3 { get; init; }
    public string? Label { get; init; }
    public bool MacroIdSpecified { get; init; }
    public string? MacroId { get; init; }
}

/// <summary>
/// 渲染层的宏/配置校验与编辑辅助（移植自 renderer/macro-utils.ts 与 Tsg809Page 中的编辑逻辑）。
/// </summary>
public static class TsgMacroUtils
{
    public const int MaxMacros = 32;
    public const int MaxMacroSteps = 100;
    public const int DelayMinMs = 0;
    public const int DelayMaxMs = 60000;
    public const int DpiMin = 200;
    public const int DpiMax = 26000;
    public const int DpiMax3311 = 24000;
    public const int KeySlotCount = 9;
    public const int MaxEncodedDelayMs = 0xffff;

    public const int SensorFlagStraight = 0x01;
    public const int SensorFlagRipple = 0x10;
    public const int SensorFlagMotionSync = 0x20;

    private static int _idCounter;

    private static string ToBase36(long value)
    {
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (value == 0)
        {
            return "0";
        }

        var negative = value < 0;
        if (negative)
        {
            value = -value;
        }

        var chars = new List<char>();
        while (value > 0)
        {
            chars.Add(digits[(int)(value % 36)]);
            value /= 36;
        }

        if (negative)
        {
            chars.Add('-');
        }

        chars.Reverse();
        return new string([.. chars]);
    }

    public static string NextId(string prefix)
    {
        var counter = Interlocked.Increment(ref _idCounter);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return $"{prefix}-{ToBase36(now)}-{ToBase36(counter)}";
    }

    public static int ClampDelay(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return 0;
        }

        var rounded = Math.Floor(value + 0.5);
        return (int)Math.Max(DelayMinMs, Math.Min(DelayMaxMs, rounded));
    }

    public static int ClampDpi(double value, int max = DpiMax)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return DpiMin;
        }

        var rounded = Math.Floor(value + 0.5);
        return (int)Math.Max(DpiMin, Math.Min(max, rounded));
    }

    public static MacroStep CreateKeyboardStep(int usage, bool down) => new()
    {
        Id = NextId("step"),
        Kind = MacroStepKind.Keyboard,
        Code = usage,
        Down = down,
        DelayMs = 0,
        Label = TsgKeycodes.KeyboardLabelFromUsage(usage),
    };

    public static MacroStep CreateMouseStep(int code, bool down) => new()
    {
        Id = NextId("step"),
        Kind = MacroStepKind.Mouse,
        Code = code,
        Down = down,
        DelayMs = 0,
        Label = TsgKeycodes.MouseMacroButtonLabel(code),
    };

    public static MacroStep CreateDelayStep(int delayMs)
    {
        var safeDelay = ClampDelay(delayMs);
        return new MacroStep
        {
            Id = NextId("step"),
            Kind = MacroStepKind.Delay,
            Code = 0,
            Down = false,
            DelayMs = safeDelay,
            Label = $"延时 {safeDelay} ms",
        };
    }

    public static MouseMacro CreateEmptyMacro(IReadOnlyList<MouseMacro> existing)
    {
        var titles = new HashSet<string>(existing.Select(macro => macro.Title), StringComparer.Ordinal);
        var number = existing.Count + 1;
        while (titles.Contains($"宏 {number}"))
        {
            number++;
        }

        return new MouseMacro
        {
            Id = NextId("macro"),
            Title = $"宏 {number}",
            Steps = [],
        };
    }

    public static string StepDisplayLabel(MacroStep step)
    {
        if (step.Kind == MacroStepKind.Delay)
        {
            return $"延时 {step.DelayMs} ms";
        }

        if (step.Kind == MacroStepKind.Mouse)
        {
            var name = TsgKeycodes.MouseMacroButtonLabel(step.Code);
            return $"{name}{(step.Down ? " 按下" : " 抬起")}";
        }

        var label = (step.Label ?? "").Trim();
        var keyName = label.Length > 0 ? label : TsgKeycodes.KeyboardLabelFromUsage(step.Code);
        return $"{keyName}{(step.Down ? " 按下" : " 抬起")}";
    }

    public static string StepKindLabel(MacroStep step) => step.Kind switch
    {
        MacroStepKind.Delay => "延时",
        MacroStepKind.Mouse => "鼠标",
        _ => "键盘",
    };

    private static bool IsSupportedMouseMacroCode(int code) => code is 1 or 2 or 4 or 8 or 16;

    /// <summary>界面层校验（比协议层更严格：限制每宏 100 步、单步延时 0–60000、按机型限制 DPI 上限）。</summary>
    public static List<string> ValidateProfile(MouseProfile profile, Tsg809Model model = Tsg809Model.Unknown)
    {
        var errors = new List<string>();
        var config = profile.Config;
        var bindings = profile.Bindings ?? [];
        var macros = profile.Macros ?? [];
        var maxDpi = model == Tsg809Model.M3311 ? DpiMax3311 : DpiMax;

        if (config.DpiLevels is null || config.DpiLevels.Count != TsgConstants.MaxDpiLevels)
        {
            errors.Add($"DPI 档位必须正好有 {TsgConstants.MaxDpiLevels} 档");
        }
        else
        {
            for (var index = 0; index < config.DpiLevels.Count; index++)
            {
                var dpi = config.DpiLevels[index];
                if (dpi < DpiMin || dpi > maxDpi)
                {
                    errors.Add($"第 {index + 1} 档 DPI 需在 {DpiMin}–{maxDpi} 之间{(model == Tsg809Model.M3311 ? "（3311 型号上限 24000）" : "")}");
                }
            }
        }

        if (config.DpiIndex < 0 || config.DpiIndex >= TsgConstants.MaxDpiLevels)
        {
            errors.Add("当前 DPI 档位无效");
        }

        if (config.ReportRateIndex < 0 || config.ReportRateIndex >= TsgConstants.ReportRateLabels.Length)
        {
            errors.Add("回报率档位无效");
        }

        if (config.LightMode < 0 || config.LightMode >= TsgConstants.LightModeLabels.Length)
        {
            errors.Add("灯光模式无效");
        }

        if (config.SleepMinutes < 0 || config.SleepMinutes > 255)
        {
            errors.Add("休眠时间需为 0–255 之间的整数（255 表示永不休眠）");
        }

        if (config.WakeupMode != 0 && config.WakeupMode != 1)
        {
            errors.Add("唤醒方式无效");
        }

        (string Name, int Value)[] byteFields =
        [
            ("LOD 值", config.LodValue),
            ("传感器位", config.SensorFlags),
            ("按键响应值", config.KeyRespond),
        ];
        foreach (var (name, value) in byteFields)
        {
            if (value < 0 || value > 255)
            {
                errors.Add($"{name}必须在 0–255 之间");
            }
        }

        if (bindings.Count != KeySlotCount)
        {
            errors.Add("按键配置不完整");
        }

        var leftBinding = bindings.FirstOrDefault(binding => binding.Index == 0);
        if (leftBinding is not null
            && !(leftBinding.Type == 32 && leftBinding.Code1 == 1 && leftBinding.Code2 == 0 && leftBinding.Code3 == 0))
        {
            errors.Add("禁止修改鼠标左键绑定");
        }

        var withIndex = new HashSet<int>();
        foreach (var binding in bindings)
        {
            var buttonName = TsgConstants.ButtonName(binding.Index);
            if (binding.Index < 0 || binding.Index >= KeySlotCount)
            {
                errors.Add("按键配置无效");
            }
            else if (!withIndex.Add(binding.Index))
            {
                errors.Add($"{buttonName} 重复");
            }

            var actionId = binding.ActionId ?? "";
            if (actionId.StartsWith("macro:", StringComparison.Ordinal))
            {
                var macroId = actionId[6..];
                var slot = macros.FindIndex(macro => macro.Id == macroId);
                if (slot < 0)
                {
                    errors.Add($"{buttonName} 绑定的宏不存在");
                }
                else if (binding.Type != 112 || binding.Code1 != slot)
                {
                    errors.Add($"{buttonName} 的宏已失效，请重新选择宏");
                }
            }
            else if (binding.Type == 112)
            {
                if (binding.Code1 < 0 || binding.Code1 >= macros.Count)
                {
                    errors.Add($"{buttonName} 绑定的宏不存在");
                }
            }
        }

        if (macros.Count > MaxMacros)
        {
            errors.Add($"宏数量不能超过 {MaxMacros} 个");
        }

        var errorsBeforeMacroSteps = errors.Count;
        for (var macroIndex = 0; macroIndex < macros.Count; macroIndex++)
        {
            var macro = macros[macroIndex];
            var name = (macro.Title ?? "").Trim();
            var prefix = $"第 {macroIndex + 1} 个宏";
            if (name.Length == 0)
            {
                errors.Add($"{prefix}的名称不能为空");
            }

            var steps = macro.Steps ?? [];
            if (steps.Count > MaxMacroSteps)
            {
                errors.Add($"{prefix}超过 {MaxMacroSteps} 步上限（当前 {steps.Count} 步）");
            }

            var hasActionStep = false;
            int? currentRecordDelay = null;
            for (var stepIndex = 0; stepIndex < steps.Count; stepIndex++)
            {
                var step = steps[stepIndex];
                var position = $"{prefix}第 {stepIndex + 1} 步";
                var delayValid = step.DelayMs >= DelayMinMs && step.DelayMs <= DelayMaxMs;
                if (step.Kind == MacroStepKind.Delay)
                {
                    if (!delayValid)
                    {
                        errors.Add($"{position}的延时需在 0–60000 毫秒之间");
                    }

                    if (!hasActionStep)
                    {
                        errors.Add($"{prefix}的第一步不能是延时步骤（延时前必须至少有一个按键或鼠标动作）");
                    }
                    else if (delayValid && currentRecordDelay is int currentDelay)
                    {
                        var combined = currentDelay + step.DelayMs;
                        if (combined > MaxEncodedDelayMs)
                        {
                            errors.Add($"宏“{macro.Title}”的连续延时合计超过 {MaxEncodedDelayMs} 毫秒（{position}）");
                        }
                        else
                        {
                            currentRecordDelay = combined;
                        }
                    }

                    continue;
                }

                if (!delayValid)
                {
                    errors.Add($"{position}的延时需在 0–60000 毫秒之间");
                }

                hasActionStep = true;
                currentRecordDelay = delayValid ? step.DelayMs : null;
                if (step.Code <= 0)
                {
                    errors.Add($"{position}的按键码无效");
                    continue;
                }

                if (step.Kind == MacroStepKind.Keyboard)
                {
                    if (step.Code < 1 || step.Code > 231)
                    {
                        errors.Add($"{position}的键盘 HID 用途码需在 1–231 之间");
                    }

                    continue;
                }

                if (step.Kind == MacroStepKind.Mouse && !IsSupportedMouseMacroCode(step.Code))
                {
                    errors.Add($"{position}使用了不支持的鼠标按键");
                }
            }
        }

        if (errors.Count == errorsBeforeMacroSteps)
        {
            try
            {
                TsgProtocol.SerializeMacroStorage(macros);
            }
            catch (Exception error)
            {
                errors.Add(TsgJson.ErrorMessage(error));
            }
        }

        return errors;
    }

    // ------------------------------------------------------------------ 编辑辅助（来自 Tsg809Page / BindingEditor）

    public static KeyBinding ApplyBindingPatch(KeyBinding binding, BindingPatch patch)
    {
        var next = binding.Clone();
        if (patch.ActionId is not null)
        {
            next.ActionId = patch.ActionId;
        }

        if (patch.Type is int type)
        {
            next.Type = type;
        }

        if (patch.Code1 is int code1)
        {
            next.Code1 = code1;
        }

        if (patch.Code2 is int code2)
        {
            next.Code2 = code2;
        }

        if (patch.Code3 is int code3)
        {
            next.Code3 = code3;
        }

        if (patch.Label is not null)
        {
            next.Label = patch.Label;
        }

        if (patch.MacroIdSpecified)
        {
            next.MacroId = string.IsNullOrEmpty(patch.MacroId) ? null : patch.MacroId;
        }

        return next;
    }

    public static List<KeyBinding> SyncMacroBindingSlots(IReadOnlyList<KeyBinding> bindings, IReadOnlyList<MouseMacro> macros)
    {
        var result = new List<KeyBinding>(bindings.Count);
        foreach (var binding in bindings)
        {
            if (string.IsNullOrEmpty(binding.MacroId))
            {
                result.Add(binding);
                continue;
            }

            var slot = -1;
            for (var index = 0; index < macros.Count; index++)
            {
                if (macros[index].Id == binding.MacroId)
                {
                    slot = index;
                    break;
                }
            }

            if (slot < 0)
            {
                result.Add(binding);
                continue;
            }

            var next = binding.Clone();
            next.ActionId = $"macro:{binding.MacroId}";
            next.Type = 112;
            next.Code1 = slot;
            next.Code2 = 0;
            next.Code3 = 0;
            result.Add(next);
        }

        return result;
    }

    /// <summary>
    /// 把当前本地宏合并进一份设备基线：配置与按键沿用基线，基线上绑定但本地已删除的宏对应的按键回退为“禁用”，
    /// 其余宏绑定同步到当前宏槽位。用于“放弃改动恢复基线”和“恢复设备基线”（后者会把合并结果真正写回设备，
    /// 避免把旧基线里的旧宏写回鼠标）。
    /// </summary>
    public static MouseProfile MergeCurrentMacrosIntoBaseline(MouseProfile baseline, IReadOnlyList<MouseMacro> macros)
    {
        var clonedMacros = macros.Select(macro => macro.Clone()).ToList();
        var disabled = TsgActions.Disabled;
        var bindings = new List<KeyBinding>(baseline.Bindings.Count);
        foreach (var source in baseline.Bindings)
        {
            var binding = source.Clone();
            if (!string.IsNullOrEmpty(binding.MacroId)
                && !clonedMacros.Any(macro => macro.Id == binding.MacroId))
            {
                // 基线里绑定的宏已被删除：与删除宏时的处理一致，回退为“禁用”。
                binding.ActionId = disabled.Id;
                binding.Type = disabled.Type;
                binding.Code1 = disabled.Code1;
                binding.Code2 = disabled.Code2;
                binding.Code3 = disabled.Code3;
                binding.Label = disabled.Label;
                binding.MacroId = null;
            }

            bindings.Add(binding);
        }

        return new MouseProfile
        {
            Id = "main",
            Name = baseline.Name,
            Config = baseline.Config.Clone(),
            Bindings = SyncMacroBindingSlots(bindings, clonedMacros),
            Macros = clonedMacros,
        };
    }

    public static bool ConfigSemanticsEqual(Tsg809Config left, Tsg809Config right)
    {
        // rawHighspeedFlags / rawWakeupFlags 是设备回传的原始位，不参与界面改动比较。
        return left.DpiIndex == right.DpiIndex
               && left.ReportRateIndex == right.ReportRateIndex
               && left.LightMode == right.LightMode
               && left.ScrollReverse == right.ScrollReverse
               && left.LodValue == right.LodValue
               && left.SensorFlags == right.SensorFlags
               && left.KeyRespond == right.KeyRespond
               && left.SleepMinutes == right.SleepMinutes
               && left.GameMode == right.GameMode
               && left.WakeupMode == right.WakeupMode
               && left.MoveLight == right.MoveLight
               && left.DpiLevels.Count == right.DpiLevels.Count
               && left.DpiLevels.SequenceEqual(right.DpiLevels);
    }

    public static bool BindingsSemanticallyEqual(IReadOnlyList<KeyBinding> left, IReadOnlyList<KeyBinding> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        // label 只是展示文案（设备读回时宏绑定会回退成“宏 N”），不参与比较。
        for (var position = 0; position < left.Count; position++)
        {
            var binding = left[position];
            var other = right[position];
            if (binding.Index != other.Index
                || binding.ActionId != other.ActionId
                || binding.Type != other.Type
                || binding.Code1 != other.Code1
                || binding.Code2 != other.Code2
                || binding.Code3 != other.Code3
                || binding.MacroId != other.MacroId)
            {
                return false;
            }
        }

        return true;
    }

    public static bool MacrosSemanticallyEqual(IReadOnlyList<MouseMacro> left, IReadOnlyList<MouseMacro> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        // 宏槽位对应数组顺序，顺序变化也视为修改。
        for (var position = 0; position < left.Count; position++)
        {
            var macro = left[position];
            var other = right[position];
            if (macro.Id != other.Id || macro.Title != other.Title || macro.Steps.Count != other.Steps.Count)
            {
                return false;
            }

            for (var stepIndex = 0; stepIndex < macro.Steps.Count; stepIndex++)
            {
                var step = macro.Steps[stepIndex];
                var otherStep = other.Steps[stepIndex];
                if (step.Kind != otherStep.Kind
                    || step.Code != otherStep.Code
                    || step.Down != otherStep.Down
                    || step.DelayMs != otherStep.DelayMs)
                {
                    return false;
                }
            }
        }

        return true;
    }

    public static bool ProfileCoreEqual(MouseProfile left, MouseProfile right)
        => ConfigSemanticsEqual(left.Config, right.Config)
           && BindingsSemanticallyEqual(left.Bindings, right.Bindings)
           && MacrosSemanticallyEqual(left.Macros, right.Macros);

    public static string SelectionLabel(KeyBinding binding)
    {
        var macroId = binding.MacroId
            ?? (binding.ActionId.StartsWith("macro:", StringComparison.Ordinal) ? binding.ActionId["macro:".Length..] : "");
        if (!string.IsNullOrEmpty(macroId) || binding.ActionId.StartsWith("macro:", StringComparison.Ordinal))
        {
            return $"macro:{macroId}";
        }

        return binding.ActionId;
    }

    public static CurrentLabelResult CurrentLabel(KeyBinding binding, IReadOnlyList<MouseMacro> macros)
    {
        var macroId = binding.MacroId
            ?? (binding.ActionId.StartsWith("macro:", StringComparison.Ordinal) ? binding.ActionId["macro:".Length..] : "");
        if (!string.IsNullOrEmpty(macroId) || binding.ActionId.StartsWith("macro:", StringComparison.Ordinal))
        {
            var boundMacro = macros.FirstOrDefault(macro => macro.Id == macroId);
            return boundMacro is null
                ? new CurrentLabelResult("宏（已不存在）", true, true)
                : new CurrentLabelResult($"宏：{(string.IsNullOrWhiteSpace(boundMacro.Title) ? "未命名宏" : boundMacro.Title.Trim())}", true, false);
        }

        var action = TsgActions.FindById(binding.ActionId);
        var label = action?.Label ?? (!string.IsNullOrEmpty(binding.Label) ? binding.Label : "设备原动作");
        return new CurrentLabelResult(label, false, false);
    }

    public static bool IsDisabledBinding(KeyBinding binding)
    {
        var disabled = TsgActions.Disabled;
        return binding.Type == disabled.Type
               && binding.Code1 == disabled.Code1
               && binding.Code2 == disabled.Code2
               && binding.Code3 == disabled.Code3
               && string.IsNullOrEmpty(binding.MacroId)
               && !binding.ActionId.StartsWith("macro:", StringComparison.Ordinal);
    }

    public static BindingPatch PatchForAction(KeyAction action) => new()
    {
        ActionId = action.Id,
        MacroIdSpecified = true,
        MacroId = null,
        Type = action.Type,
        Code1 = action.Code1,
        Code2 = action.Code2,
        Code3 = action.Code3,
        Label = action.Label,
    };

    public static BindingPatch PatchForMacro(MouseMacro macro, int slot) => new()
    {
        ActionId = $"macro:{macro.Id}",
        MacroIdSpecified = true,
        MacroId = macro.Id,
        Type = 112,
        Code1 = slot,
        Code2 = 0,
        Code3 = 0,
        Label = string.IsNullOrWhiteSpace(macro.Title) ? "未命名宏" : macro.Title.Trim(),
    };
}
