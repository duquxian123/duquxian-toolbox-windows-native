using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

/// <summary>
/// TSG809 厂商 HID 协议：命令编码、响应解析、配置/按键/宏校验与序列化。
/// 逐函数移植自 Electron 版 shared/protocol.ts。
/// </summary>
public static class TsgProtocol
{
    public const int CommandReportId = 0;
    public const int MacroReportId = 6;
    public const int ReportPayloadLength = 64;
    public const int MacroStorageSize = 4096;
    public const int MacroChunkSize = 56;
    public const int MaxMacroCount = 32;

    private const int MacroTableSize = 64;
    private const int MacroDataOffset = 68;
    private const int MaxEncodedDelayMs = 0xffff;

    private const int DpiMinLimit = 200;
    private const int DpiMaxLimit3311 = 24000;
    private const int DpiMaxLimit3395 = 26000;

    private static readonly int[] DefaultDpiLevels = [800, 1600, 2400, 3200, 5000, 12000];
    private static readonly HashSet<int> MouseMacroCodes = [1, 2, 4, 8, 16];

    // 实测 TSG809 槽位 9（绑定索引 8，滚轮后方的按键）可正常写入且实际功能按写入值生效，
    // 但无论写入什么，读回恒为 00 00 00 00，设备无法报告该槽位的真实绑定。
    public static readonly IReadOnlySet<int> UnreadableBindingIndexes = new HashSet<int> { 8 };

    private static readonly (string ActionId, string FallbackLabel)[] SlotDefaults =
    [
        ("mouse.left", "鼠标左键"),
        ("mouse.right", "鼠标右键"),
        ("mouse.middle", "鼠标中键"),
        ("mouse.backward", "后退"),
        ("mouse.forward", "前进"),
        ("mouse.dpiCycle", "DPI 切换"),
        ("mouse.scrollUp", "滚轮上"),
        ("mouse.scrollDown", "滚轮下"),
        ("mouse.light", "灯光切换"),
    ];

    public static bool IsBindingReadbackReliable(int index) => !UnreadableBindingIndexes.Contains(index);

    // ------------------------------------------------------------------ 默认值与深拷贝

    private static Tsg809Config DefaultConfig() => new()
    {
        DpiIndex = 2,
        DpiLevels = [.. DefaultDpiLevels],
        ReportRateIndex = 3,
        LightMode = 0,
        ScrollReverse = false,
        LodValue = 1,
        SensorFlags = 0x35,
        KeyRespond = 8,
        SleepMinutes = 10,
        GameMode = false,
        WakeupMode = 1,
        MoveLight = true,
    };

    private static KeyBinding ResolvedDefaultBinding(int index)
    {
        var (actionId, fallbackLabel) = index >= 0 && index < SlotDefaults.Length ? SlotDefaults[index] : SlotDefaults[0];
        var action = TsgActions.FindById(actionId);
        if (action is null)
        {
            return new KeyBinding
            {
                Index = index,
                ActionId = actionId,
                Type = 32,
                Code1 = 0,
                Code2 = 0,
                Code3 = 0,
                Label = fallbackLabel,
            };
        }

        return new KeyBinding
        {
            Index = index,
            ActionId = action.Id,
            Type = action.Type,
            Code1 = action.Code1,
            Code2 = action.Code2,
            Code3 = action.Code3,
            Label = action.Label,
        };
    }

    private static List<KeyBinding> DefaultBindings()
    {
        var list = new List<KeyBinding>(TsgConstants.KeySlotCount);
        for (var index = 0; index < TsgConstants.KeySlotCount; index++)
        {
            list.Add(ResolvedDefaultBinding(index));
        }

        return list;
    }

    public static MouseProfile CreateDefaultProfile() => new()
    {
        Id = "main",
        Name = "TSG809 默认配置",
        Config = DefaultConfig(),
        Bindings = DefaultBindings(),
        Macros = [],
    };

    public static MouseState CreateDefaultState() => new()
    {
        Version = 1,
        Profile = CreateDefaultProfile(),
    };

    // ------------------------------------------------------------------ JSON 值读取辅助（对齐 JS Number()/布尔/字符串语义）

    private static bool TryProp(JsonObject? obj, string key, out JsonNode? value)
    {
        if (obj is not null && obj.TryGetPropertyValue(key, out value))
        {
            return true;
        }

        value = null;
        return false;
    }

    private static double NumberOf(JsonObject? obj, string key)
    {
        if (!TryProp(obj, key, out var node))
        {
            return double.NaN; // JS: Number(undefined) = NaN
        }

        return NumberOf(node);
    }

    private static double NumberOf(JsonNode? node)
    {
        if (node is null)
        {
            return 0; // JS: Number(null) = 0
        }

        switch (node.GetValueKind())
        {
            case JsonValueKind.Number:
                if (node is JsonValue numeric)
                {
                    if (numeric.TryGetValue<double>(out var d))
                    {
                        return d;
                    }

                    if (numeric.TryGetValue<long>(out var l))
                    {
                        return l;
                    }

                    if (numeric.TryGetValue<int>(out var i))
                    {
                        return i;
                    }
                }

                return double.TryParse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : double.NaN;
            case JsonValueKind.True:
                return 1;
            case JsonValueKind.False:
                return 0;
            case JsonValueKind.String:
                return ParseJsNumberString(node.GetValue<string>());
            default:
                return double.NaN;
        }
    }

    private static double ParseJsNumberString(string? raw)
    {
        var trimmed = (raw ?? "").Trim();
        if (trimmed.Length == 0)
        {
            return 0; // JS: Number("") = 0
        }

        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return long.TryParse(trimmed[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex)
                ? hex
                : double.NaN;
        }

        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : double.NaN;
    }

    private static string? GetString(JsonObject? obj, string key)
    {
        if (!TryProp(obj, key, out var node) || node is null)
        {
            return null;
        }

        return node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;
    }

    private static bool BoolOf(JsonObject? obj, string key, bool fallback)
    {
        if (!TryProp(obj, key, out var node) || node is null)
        {
            return fallback;
        }

        var kind = node.GetValueKind();
        return kind == JsonValueKind.True ? true : kind == JsonValueKind.False ? false : fallback;
    }

    private static int ClampInteger(double number, int min, int max, int fallback)
    {
        if (double.IsNaN(number) || double.IsInfinity(number))
        {
            return fallback;
        }

        var rounded = Math.Floor(number + 0.5); // JS Math.round
        if (rounded < min)
        {
            return min;
        }

        if (rounded > max)
        {
            return max;
        }

        return (int)rounded;
    }

    private static int ClampInteger(JsonObject? obj, string key, int min, int max, int fallback)
        => ClampInteger(NumberOf(obj, key), min, max, fallback);

    private static int ByteOf(double value, int fallback = 0) => ClampInteger(value, 0, 255, fallback);

    private static int ByteOf(int value) => Math.Max(0, Math.Min(255, value));

    private static string Slice(string value, int length) => value.Length <= length ? value : value[..length];

    // ------------------------------------------------------------------ 绑定解析

    private static KeyBinding? FindFallbackBinding(IReadOnlyList<KeyBinding>? bindings, int index)
    {
        if (bindings is null)
        {
            return null;
        }

        foreach (var binding in bindings)
        {
            if (binding is not null && binding.Index == index)
            {
                return binding;
            }
        }

        return index >= 0 && index < bindings.Count ? bindings[index] : null;
    }

    private static JsonNode? FindFallbackJsonBinding(JsonArray? bindings, int index)
    {
        if (bindings is null)
        {
            return null;
        }

        foreach (var item in bindings)
        {
            if (item is JsonObject candidate
                && TryProp(candidate, "index", out var indexNode)
                && indexNode is not null
                && indexNode.GetValueKind() == JsonValueKind.Number
                && NumberOf(indexNode) == index)
            {
                return item;
            }
        }

        return index >= 0 && index < bindings.Count ? bindings[index] : null;
    }

    private static string LabelForMacro(string title) => $"宏：{title}";

    public static KeyBinding ResolveBinding(KeyBinding? binding, IReadOnlyList<MouseMacro>? macros = null, KeyBinding? fallback = null)
    {
        macros ??= Array.Empty<MouseMacro>();
        var index = ClampInteger(binding?.Index ?? double.NaN, 0, TsgConstants.KeySlotCount - 1, fallback?.Index ?? 0);
        var actionId = binding?.ActionId is { } id ? id.Trim() : "";
        var bindingLabel = binding?.Label;

        if (actionId.StartsWith("macro:", StringComparison.Ordinal))
        {
            var macroId = actionId["macro:".Length..];
            var slot = IndexOfMacro(macros, macroId);
            if (slot >= 0 && slot < MaxMacroCount)
            {
                var macro = macros[slot];
                return new KeyBinding
                {
                    Index = index,
                    ActionId = actionId,
                    Type = 112,
                    Code1 = slot,
                    Code2 = 0,
                    Code3 = 0,
                    Label = !string.IsNullOrWhiteSpace(bindingLabel)
                        ? Slice(bindingLabel!.Trim(), 48)
                        : LabelForMacro(macro.Title),
                    MacroId = macroId,
                };
            }

            return new KeyBinding
            {
                Index = index,
                ActionId = actionId,
                Type = 112,
                Code1 = ClampInteger(binding?.Code1 ?? double.NaN, 0, MaxMacroCount - 1, 0),
                Code2 = 0,
                Code3 = 0,
                Label = !string.IsNullOrWhiteSpace(bindingLabel)
                    ? Slice(bindingLabel!.Trim(), 48)
                    : $"宏：{(macroId.Length > 0 ? macroId : "未知")}",
                MacroId = macroId,
            };
        }

        var action = actionId.Length > 0 ? TsgActions.FindById(actionId) : null;
        if (action is not null)
        {
            return new KeyBinding
            {
                Index = index,
                ActionId = action.Id,
                Type = action.Type,
                Code1 = action.Code1,
                Code2 = action.Code2,
                Code3 = action.Code3,
                Label = action.Label,
            };
        }

        var type = ByteOf(binding?.Type ?? double.NaN, fallback?.Type ?? 32);
        var code1 = ByteOf(binding?.Code1 ?? double.NaN, fallback?.Code1 ?? 0);
        var code2 = ByteOf(binding?.Code2 ?? double.NaN, fallback?.Code2 ?? 0);
        var code3 = ByteOf(binding?.Code3 ?? double.NaN, fallback?.Code3 ?? 0);
        var matched = TsgActions.Find(type, code1, code2, code3);
        if (matched is not null)
        {
            return new KeyBinding
            {
                Index = index,
                ActionId = matched.Id,
                Type = matched.Type,
                Code1 = matched.Code1,
                Code2 = matched.Code2,
                Code3 = matched.Code3,
                Label = matched.Label,
            };
        }

        var macroIdRaw = binding?.MacroId;
        var rawMacroId = !string.IsNullOrWhiteSpace(macroIdRaw) ? Slice(macroIdRaw!.Trim(), 80) : null;
        return new KeyBinding
        {
            Index = index,
            ActionId = actionId.Length > 0 ? actionId : $"raw:{type}:{code1}:{code2}:{code3}",
            Type = type,
            Code1 = code1,
            Code2 = code2,
            Code3 = code3,
            Label = !string.IsNullOrWhiteSpace(bindingLabel)
                ? Slice(bindingLabel!.Trim(), 48)
                : !string.IsNullOrEmpty(fallback?.Label) ? fallback!.Label : "自定义动作",
            MacroId = rawMacroId,
        };
    }

    private static int IndexOfMacro(IReadOnlyList<MouseMacro> macros, string macroId)
    {
        for (var index = 0; index < macros.Count; index++)
        {
            if (macros[index].Id == macroId)
            {
                return index;
            }
        }

        return -1;
    }

    // ------------------------------------------------------------------ 配置/宏清洗（JSON 边界，容忍脏数据）

    private static List<MouseMacro> SanitizeMacros(JsonNode? input)
    {
        var macros = new List<MouseMacro>();
        if (input is not JsonArray array)
        {
            return macros;
        }

        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        var macroLimit = Math.Min(array.Count, MaxMacroCount);
        for (var macroIndex = 0; macroIndex < macroLimit; macroIndex++)
        {
            if (array[macroIndex] is not JsonObject source)
            {
                continue;
            }

            var rawId = GetString(source, "id");
            var id = !string.IsNullOrWhiteSpace(rawId)
                ? Slice(rawId!.Trim(), 80)
                : $"macro-{macroIndex + 1}";
            if (usedIds.Contains(id))
            {
                var suffix = 2;
                while (usedIds.Contains($"{id}-{suffix}"))
                {
                    suffix++;
                }

                id = $"{id}-{suffix}";
            }

            usedIds.Add(id);
            var rawTitle = GetString(source, "title");
            var title = !string.IsNullOrWhiteSpace(rawTitle)
                ? Slice(rawTitle!.Trim(), 40)
                : $"宏 {macroIndex + 1}";

            var steps = new List<MacroStep>();
            if (TryProp(source, "steps", out var stepsNode) && stepsNode is JsonArray stepArray)
            {
                var stepLimit = Math.Min(stepArray.Count, 512);
                for (var stepIndex = 0; stepIndex < stepLimit; stepIndex++)
                {
                    if (stepArray[stepIndex] is not JsonObject rawStep)
                    {
                        continue;
                    }

                    var kind = MacroStepKindExtensions.FromWireString(GetString(rawStep, "kind"));
                    if (kind is null)
                    {
                        continue;
                    }

                    var code = kind == MacroStepKind.Delay
                        ? 0
                        : ByteOf(NumberOf(rawStep, "code"), kind == MacroStepKind.Mouse ? 1 : 0);
                    var rawStepId = GetString(rawStep, "id");
                    var rawLabel = GetString(rawStep, "label");
                    steps.Add(new MacroStep
                    {
                        Id = !string.IsNullOrWhiteSpace(rawStepId)
                            ? Slice(rawStepId!.Trim(), 80)
                            : $"{id}-step-{stepIndex + 1}",
                        Kind = kind.Value,
                        Code = code,
                        Down = BoolOf(rawStep, "down", false),
                        DelayMs = ClampInteger(rawStep, "delayMs", 0, MaxEncodedDelayMs, 0),
                        Label = !string.IsNullOrWhiteSpace(rawLabel)
                            ? Slice(rawLabel!.Trim(), 40)
                            : kind == MacroStepKind.Delay
                                ? "延时"
                                : kind == MacroStepKind.Mouse
                                    ? $"鼠标按键 {code}"
                                    : $"键盘 HID {code}",
                    });
                }
            }

            macros.Add(new MouseMacro { Id = id, Title = title, Steps = steps });
        }

        return macros;
    }

    private static Tsg809Config SanitizeConfig(JsonObject? source, Tsg809Config fallback)
    {
        source ??= [];
        int? rawHighspeedFlags = null;
        int? rawWakeupFlags = null;
        if (TryProp(source, "rawHighspeedFlags", out var hsNode) && IsByteNumber(hsNode))
        {
            rawHighspeedFlags = (int)NumberOf(hsNode);
        }

        if (TryProp(source, "rawWakeupFlags", out var wkNode) && IsByteNumber(wkNode))
        {
            rawWakeupFlags = (int)NumberOf(wkNode);
        }

        var sourceLevels = TryProp(source, "dpiLevels", out var levelsNode) ? levelsNode as JsonArray : null;
        var dpiLevels = new List<int>(TsgConstants.MaxDpiLevels);
        for (var index = 0; index < TsgConstants.MaxDpiLevels; index++)
        {
            var fallbackLevel = index < fallback.DpiLevels.Count ? fallback.DpiLevels[index] : DefaultDpiLevels[index];
            double raw = index < (sourceLevels?.Count ?? 0) && sourceLevels is not null
                ? NumberOf(sourceLevels[index])
                : double.NaN;
            dpiLevels.Add(ClampInteger(raw, DpiMinLimit, DpiMaxLimit3395, fallbackLevel));
        }

        return new Tsg809Config
        {
            DpiIndex = ClampInteger(source, "dpiIndex", 0, TsgConstants.MaxDpiLevels - 1, fallback.DpiIndex),
            DpiLevels = dpiLevels,
            ReportRateIndex = ClampInteger(source, "reportRateIndex", 0, 3, fallback.ReportRateIndex),
            LightMode = ClampInteger(source, "lightMode", 0, 6, fallback.LightMode),
            ScrollReverse = BoolOf(source, "scrollReverse", fallback.ScrollReverse),
            LodValue = ByteOf(NumberOf(source, "lodValue"), fallback.LodValue),
            SensorFlags = ByteOf(NumberOf(source, "sensorFlags"), fallback.SensorFlags),
            KeyRespond = ByteOf(NumberOf(source, "keyRespond"), fallback.KeyRespond),
            SleepMinutes = ClampInteger(source, "sleepMinutes", 0, 255, fallback.SleepMinutes),
            GameMode = BoolOf(source, "gameMode", fallback.GameMode),
            WakeupMode = ClampInteger(source, "wakeupMode", 0, 1, fallback.WakeupMode),
            MoveLight = BoolOf(source, "moveLight", fallback.MoveLight),
            RawHighspeedFlags = rawHighspeedFlags,
            RawWakeupFlags = rawWakeupFlags,
        };
    }

    private static bool IsByteNumber(JsonNode? node)
    {
        if (node is null || node.GetValueKind() != JsonValueKind.Number)
        {
            return false;
        }

        var number = NumberOf(node);
        return !double.IsNaN(number) && !double.IsInfinity(number) && number == Math.Floor(number) && number >= 0 && number <= 255;
    }

    public static MouseProfile SanitizeProfile(JsonNode? input)
    {
        var baseProfile = CreateDefaultProfile();
        var source = input as JsonObject;
        var macros = SanitizeMacros(TryProp(source, "macros", out var macrosNode) ? macrosNode : null);
        var sourceBindings = TryProp(source, "bindings", out var bindingsNode) ? bindingsNode as JsonArray : null;

        var bindings = new List<KeyBinding>(TsgConstants.KeySlotCount);
        for (var index = 0; index < TsgConstants.KeySlotCount; index++)
        {
            var fallback = baseProfile.Bindings[index];
            if (FindFallbackJsonBinding(sourceBindings, index) is not JsonObject candidate)
            {
                bindings.Add(fallback);
                continue;
            }

            bindings.Add(ResolveBinding(
                new KeyBinding
                {
                    Index = index,
                    ActionId = GetString(candidate, "actionId") ?? "",
                    Type = ByteOf(NumberOf(candidate, "type"), fallback.Type),
                    Code1 = ByteOf(NumberOf(candidate, "code1"), fallback.Code1),
                    Code2 = ByteOf(NumberOf(candidate, "code2"), fallback.Code2),
                    Code3 = ByteOf(NumberOf(candidate, "code3"), fallback.Code3),
                    Label = GetString(candidate, "label") ?? fallback.Label,
                    MacroId = GetString(candidate, "macroId"),
                },
                macros,
                fallback));
        }

        var rawName = GetString(source, "name");
        var name = !string.IsNullOrWhiteSpace(rawName) ? Slice(rawName!.Trim(), 48) : baseProfile.Name;
        var configSource = TryProp(source, "config", out var configNode) ? configNode as JsonObject : null;
        return new MouseProfile
        {
            Id = "main",
            Name = name,
            Config = SanitizeConfig(configSource, baseProfile.Config),
            Bindings = bindings,
            Macros = macros,
        };
    }

    public static MouseProfile SanitizeProfile(MouseProfile input)
        => SanitizeProfile(TsgJson.ToNode(input));

    // ------------------------------------------------------------------ 校验

    private static List<string> ValidateConfig(Tsg809Config config)
    {
        var errors = new List<string>();
        if (config.DpiIndex < 0 || config.DpiIndex >= TsgConstants.MaxDpiLevels)
        {
            errors.Add("DPI 档位索引必须在 0–5 之间");
        }

        if (config.DpiLevels is null || config.DpiLevels.Count != TsgConstants.MaxDpiLevels)
        {
            errors.Add("必须提供 6 档 DPI");
        }

        if (config.DpiLevels is not null)
        {
            for (var index = 0; index < config.DpiLevels.Count; index++)
            {
                var value = config.DpiLevels[index];
                if (value < DpiMinLimit || value > DpiMaxLimit3395)
                {
                    errors.Add($"第 {index + 1} 档 DPI 必须在 200–26000 之间（3311 型号上限为 24000）");
                }
            }
        }

        if (config.ReportRateIndex < 0 || config.ReportRateIndex > 3)
        {
            errors.Add("回报率索引必须在 0–3 之间");
        }

        if (config.LightMode < 0 || config.LightMode > 6)
        {
            errors.Add("灯光模式必须在 0–6 之间");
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

        if (config.SleepMinutes < 0 || config.SleepMinutes > 255)
        {
            errors.Add("休眠时间必须在 0–255 之间（255 表示永不休眠）");
        }

        if (config.WakeupMode != 0 && config.WakeupMode != 1)
        {
            errors.Add("唤醒方式必须为 0 或 1");
        }

        return errors;
    }

    private static List<string> ValidateMacroStep(MacroStep step, string macroTitle)
    {
        var prefix = $"宏“{macroTitle}”";
        if (step.DelayMs < 0 || step.DelayMs > MaxEncodedDelayMs)
        {
            return [$"{prefix}的延时必须是 0–65535 毫秒"];
        }

        if (step.Kind == MacroStepKind.Delay)
        {
            return [];
        }

        if (step.Code < 0 || step.Code > 255)
        {
            return [$"{prefix}的动作码必须在 0–255 之间"];
        }

        if (step.Kind == MacroStepKind.Mouse)
        {
            if (!MouseMacroCodes.Contains(step.Code))
            {
                return [$"{prefix}的鼠标动作码必须是 1、2、4、8 或 16"];
            }

            return [];
        }

        if (step.Code < 1 || step.Code > 231)
        {
            return [$"{prefix}的键盘 HID 用途码必须在 1–231 之间"];
        }

        return [];
    }

    public static List<string> ValidateProfile(MouseProfile profile)
    {
        var errors = new List<string>();
        if (profile.Id != "main")
        {
            errors.Add("配置 ID 必须为 main");
        }

        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            errors.Add("配置名称不能为空");
        }

        errors.AddRange(ValidateConfig(profile.Config));

        if (profile.Bindings is null || profile.Bindings.Count != TsgConstants.KeySlotCount)
        {
            errors.Add("按键配置不完整");
        }
        else
        {
            var seen = new HashSet<int>();
            foreach (var binding in profile.Bindings)
            {
                var buttonName = TsgConstants.ButtonName(binding.Index);
                if (binding.Index < 0 || binding.Index >= TsgConstants.KeySlotCount)
                {
                    errors.Add("按键配置无效");
                }
                else if (!seen.Add(binding.Index))
                {
                    errors.Add($"{buttonName} 重复");
                }

                (string Name, int Value)[] fields =
                [
                    ("type", binding.Type),
                    ("code1", binding.Code1),
                    ("code2", binding.Code2),
                    ("code3", binding.Code3),
                ];
                foreach (var (name, value) in fields)
                {
                    if (value < 0 || value > 255)
                    {
                        errors.Add($"{buttonName} 的动作参数无效");
                    }
                }

                var actionId = binding.ActionId ?? "";
                if (actionId.StartsWith("macro:", StringComparison.Ordinal))
                {
                    var macroId = actionId["macro:".Length..];
                    var slot = IndexOfMacro(profile.Macros ?? [], macroId);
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
                    var macros = profile.Macros ?? [];
                    if (binding.Code1 < 0 || binding.Code1 >= macros.Count)
                    {
                        errors.Add($"{buttonName} 绑定的宏不存在");
                    }
                }

                if (binding.Index == 0
                    && !(binding.Type == 32 && binding.Code1 == 1 && binding.Code2 == 0 && binding.Code3 == 0))
                {
                    errors.Add("禁止修改鼠标左键绑定");
                }
            }
        }

        if (profile.Macros is null)
        {
            errors.Add("宏列表格式错误");
        }
        else
        {
            if (profile.Macros.Count > MaxMacroCount)
            {
                errors.Add($"宏数量不能超过 {MaxMacroCount} 个");
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var macro in profile.Macros)
            {
                var id = macro.Id ?? "";
                if (string.IsNullOrWhiteSpace(id))
                {
                    errors.Add("宏 ID 不能为空");
                }

                if (!ids.Add(id))
                {
                    errors.Add($"宏 ID “{id}”重复");
                }

                if (string.IsNullOrWhiteSpace(macro.Title))
                {
                    errors.Add($"宏“{id}”名称不能为空");
                }

                if (macro.Steps is not null)
                {
                    foreach (var step in macro.Steps)
                    {
                        errors.AddRange(ValidateMacroStep(step, macro.Title ?? ""));
                    }
                }
            }

            try
            {
                SerializeMacroStorage(profile.Macros);
            }
            catch (Exception error)
            {
                errors.Add(TsgJson.ErrorMessage(error));
            }
        }

        return errors;
    }

    // ------------------------------------------------------------------ 读取命令

    private static EncodedCommand Command(int reportId, int[] header, string label)
    {
        var payload = new byte[ReportPayloadLength];
        var length = Math.Min(header.Length, payload.Length);
        for (var index = 0; index < length; index++)
        {
            payload[index] = (byte)ByteOf(header[index]);
        }

        return new EncodedCommand(reportId, payload, label);
    }

    public static EncodedCommand BuildVersionReadCommand()
        => Command(CommandReportId, [0x55, 0x03], "读取鼠标固件版本");

    public static EncodedCommand BuildBatteryReadCommand()
        => Command(CommandReportId, [0x55, 0x30, 0xa5, 0x0b, 0x2e, 0x01, 0x01, 0x01], "读取电量");

    public static EncodedCommand BuildConfigReadCommand()
        => Command(CommandReportId, [0x55, 0x0e, 0xa5, 0x0b, 0x30, 0x01, 0x01, 0x01], "读取鼠标配置");

    public static EncodedCommand BuildBindingsReadCommand()
        => Command(CommandReportId, [0x55, 0x08, 0xa5, 0x0b, 0x2c, 0x00, 0x00, 0x00], "读取按键映射");

    // ------------------------------------------------------------------ 写入命令

    public static EncodedCommand BuildConfigWriteCommand(Tsg809Config config)
    {
        var normalized = SanitizeConfig(TsgJson.ToNode(config) as JsonObject, DefaultConfig());
        var payload = new byte[ReportPayloadLength];
        payload[0] = 0x55;
        payload[1] = 0x0f;
        payload[2] = 0xae;
        payload[3] = 0x0a;
        payload[4] = 0x2f;
        payload[5] = 0x01;
        payload[6] = 0x01;
        payload[7] = 0x01;
        payload[8] = 0x00;
        payload[9] = (byte)ByteOf(normalized.LightMode);
        payload[10] = (byte)(normalized.ReportRateIndex + 1);
        payload[11] = TsgConstants.MaxDpiLevels;
        payload[12] = (byte)(normalized.DpiIndex + 1);
        for (var index = 0; index < normalized.DpiLevels.Count && index < TsgConstants.MaxDpiLevels; index++)
        {
            var bounded = ClampInteger(normalized.DpiLevels[index], 0, 0xffff, DefaultDpiLevels[index]);
            payload[13 + index * 2] = (byte)(bounded & 0xff);
            payload[14 + index * 2] = (byte)((bounded >> 8) & 0xff);
        }

        payload[48] = (byte)(normalized.ScrollReverse ? 1 : 0);
        payload[49] = (byte)ByteOf(normalized.LodValue);
        payload[50] = (byte)ByteOf(normalized.SensorFlags);
        payload[51] = (byte)ByteOf(normalized.KeyRespond);
        payload[52] = (byte)ByteOf(normalized.SleepMinutes);
        var gameBase = normalized.RawHighspeedFlags ?? 0;
        payload[53] = (byte)((gameBase & 0xfe) | (normalized.GameMode ? 0x01 : 0x00));
        int? wakeupRaw = normalized.RawWakeupFlags is int rawWakeup ? (rawWakeup >> 4) & 0x0f : null;
        int? moveRaw = normalized.RawWakeupFlags is int rawMove ? rawMove & 0x0f : null;
        var wakeupHigh =
            wakeupRaw is int wr && (wr & 0x01) == (normalized.WakeupMode & 0x01)
                ? wr
                : normalized.WakeupMode & 0x0f;
        var moveLow = normalized.MoveLight
            ? (moveRaw is int mr && mr != 0 ? mr : 0x01)
            : 0x00;
        payload[54] = (byte)(((wakeupHigh & 0x0f) << 4) | (moveLow & 0x0f));
        return new EncodedCommand(CommandReportId, payload, "写入鼠标配置");
    }

    public static EncodedCommand BuildLightModeCommand(int lightMode)
    {
        var normalized = ByteOf(lightMode);
        return Command(
            CommandReportId,
            [0x55, 0x21, 0x00, 0x00, 0x03, 0, 0, 0, 0, 0, normalized],
            "设置灯光模式");
    }

    public static EncodedCommand BuildBindingsWriteCommand(IReadOnlyList<KeyBinding> bindings)
    {
        var payload = new byte[ReportPayloadLength];
        payload[0] = 0x55;
        payload[1] = 0x09;
        payload[2] = 0xa5;
        payload[3] = 0x22;
        payload[4] = 0x2c;
        payload[5] = 0x00;
        payload[6] = 0x00;
        payload[7] = 0x00;
        for (var index = 0; index < TsgConstants.KeySlotCount; index++)
        {
            var binding = FindFallbackBinding(bindings, index)
                ?? (index < bindings.Count ? bindings[index] : null)
                ?? ResolvedDefaultBinding(index);
            var offset = 8 + index * 4;
            payload[offset] = (byte)ByteOf(binding.Type);
            payload[offset + 1] = (byte)ByteOf(binding.Code1);
            payload[offset + 2] = (byte)ByteOf(binding.Code2);
            payload[offset + 3] = (byte)ByteOf(binding.Code3);
        }

        // The vendor app keeps the unused trailing fire-key defaults in this frame.
        payload[44] = 0x21;
        payload[45] = 0x61;
        payload[46] = 0x00;
        payload[47] = 0x00;
        return new EncodedCommand(CommandReportId, payload, "写入按键映射");
    }

    // ------------------------------------------------------------------ 响应解析

    private static int U16Le(int low, int high)
        => (ByteOf(low) | (ByteOf(high) << 8)) & 0xffff;

    private static int ValidateDpiValue(double value, int fallback)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return fallback;
        }

        return Math.Max(50, Math.Min(50000, (int)Math.Floor(value + 0.5)));
    }

    public static Tsg809Config? ParseConfigResponse(IReadOnlyList<int> bytes, Tsg809Config fallback, bool allowBlankFallback = true)
    {
        if (bytes is null || bytes.Count < 55 || bytes[0] != 0xaa || bytes[1] != 0x0e)
        {
            return null;
        }

        var fallbackClone = fallback.Clone();
        var dpiBytes = new[] { bytes[13], bytes[14], bytes[15] };
        if (dpiBytes.All(value => value == 0x00) || dpiBytes.All(value => value == 0xff))
        {
            return allowBlankFallback ? fallbackClone : null;
        }

        var dpiLevels = new List<int>(TsgConstants.MaxDpiLevels);
        for (var index = 0; index < TsgConstants.MaxDpiLevels; index++)
        {
            var fallbackLevel = index < fallbackClone.DpiLevels.Count ? fallbackClone.DpiLevels[index] : DefaultDpiLevels[index];
            dpiLevels.Add(ValidateDpiValue(U16Le(bytes[13 + index * 2], bytes[14 + index * 2]), fallbackLevel));
        }

        var gameMode = (bytes[53] & 0x01) != 0;
        var wakeupMode = (bytes[54] >> 4) & 0x01;
        var moveLight = (bytes[54] & 0x0f) != 0;
        var canonicalFlags = ((wakeupMode & 0x0f) << 4) | (moveLight ? 0x01 : 0x00);
        return new Tsg809Config
        {
            DpiIndex = ClampInteger(bytes[12] - 1, 0, TsgConstants.MaxDpiLevels - 1, 0),
            DpiLevels = dpiLevels,
            ReportRateIndex = ClampInteger(bytes[10] - 1, 0, 3, fallbackClone.ReportRateIndex),
            LightMode = ByteOf(bytes[9], fallbackClone.LightMode),
            ScrollReverse = bytes[48] != 0,
            LodValue = ByteOf(bytes[49], fallbackClone.LodValue),
            SensorFlags = ByteOf(bytes[50], fallbackClone.SensorFlags),
            KeyRespond = ByteOf(bytes[51], fallbackClone.KeyRespond),
            SleepMinutes = ClampInteger(bytes[52], 0, 255, fallbackClone.SleepMinutes),
            GameMode = gameMode,
            WakeupMode = wakeupMode,
            MoveLight = moveLight,
            RawHighspeedFlags = bytes[53] != (gameMode ? 0x01 : 0x00) ? bytes[53] : null,
            RawWakeupFlags = bytes[54] != canonicalFlags ? bytes[54] : null,
        };
    }

    public static List<KeyBinding>? ParseBindingsResponse(IReadOnlyList<int> bytes, IReadOnlyList<KeyBinding> fallback)
    {
        if (bytes is null
            || bytes.Count < 8 + TsgConstants.KeySlotCount * 4
            || bytes[0] != 0xaa
            || bytes[1] != 0x08)
        {
            return null;
        }

        var result = new List<KeyBinding>(TsgConstants.KeySlotCount);
        for (var index = 0; index < TsgConstants.KeySlotCount; index++)
        {
            var offset = 8 + index * 4;
            var type = ByteOf(bytes[offset]);
            var code1 = ByteOf(bytes[offset + 1]);
            var code2 = ByteOf(bytes[offset + 2]);
            var code3 = ByteOf(bytes[offset + 3]);
            var baseBinding = FindFallbackBinding(fallback, index);
            if ((type == 0 || type == 255) && baseBinding is not null)
            {
                var substituted = baseBinding.Clone();
                substituted.Index = index;
                result.Add(substituted);
                continue;
            }

            if (type == 112)
            {
                var macroId = baseBinding is not null
                              && baseBinding.Type == 112
                              && baseBinding.Code1 == code1
                              && !string.IsNullOrEmpty(baseBinding.MacroId)
                    ? baseBinding.MacroId!
                    : $"slot-{code1}";
                var actionId = $"macro:{macroId}";
                var label = baseBinding is not null
                            && baseBinding.Type == 112
                            && baseBinding.Code1 == code1
                            && !string.IsNullOrEmpty(baseBinding.Label)
                    ? baseBinding.Label
                    : $"宏 {code1 + 1}";
                result.Add(new KeyBinding
                {
                    Index = index,
                    ActionId = actionId,
                    Type = type,
                    Code1 = code1,
                    Code2 = code2,
                    Code3 = code3,
                    Label = label,
                    MacroId = macroId,
                });
                continue;
            }

            var matched = TsgActions.Find(type, code1, code2, code3);
            if (matched is not null)
            {
                result.Add(new KeyBinding
                {
                    Index = index,
                    ActionId = matched.Id,
                    Type = type,
                    Code1 = code1,
                    Code2 = code2,
                    Code3 = code3,
                    Label = matched.Label,
                });
                continue;
            }

            result.Add(new KeyBinding
            {
                Index = index,
                ActionId = $"raw:{type}:{code1}:{code2}:{code3}",
                Type = type,
                Code1 = code1,
                Code2 = code2,
                Code3 = code3,
                Label = !string.IsNullOrEmpty(baseBinding?.Label) ? baseBinding!.Label : "自定义按键",
            });
        }

        return result;
    }

    public static string? ParseVersionResponse(IReadOnlyList<int> bytes)
    {
        if (bytes is null || bytes.Count < 26 || bytes[0] != 0xaa || bytes[1] != 0x03)
        {
            return null;
        }

        static char Digit(int value) => value >= 0x30 && value <= 0x39 ? (char)value : '0';
        return $"{Digit(bytes[23])}.{Digit(bytes[24])}.{Digit(bytes[25])}";
    }

    public static BatteryInfo? ParseBatteryResponse(IReadOnlyList<int> bytes)
    {
        if (bytes is null || bytes.Count < 10 || bytes[0] != 0xaa || bytes[1] != 0x30)
        {
            return null;
        }

        var battery = ByteOf(bytes[8]);
        if (battery > 100)
        {
            return null;
        }

        return new BatteryInfo(battery, bytes[9] != 0);
    }

    // ------------------------------------------------------------------ 宏存储编码

    private static void PushDelay(List<int[]> records, int delayMs, string macroTitle)
    {
        var prefix = !string.IsNullOrWhiteSpace(macroTitle) ? $"宏“{macroTitle}”" : "宏";
        if (records.Count == 0)
        {
            throw new Tsg809Exception($"{prefix}的延时步骤之前必须至少有一个按键或鼠标动作");
        }

        var previous = records[^1];
        var current = previous[0] | (previous[1] << 8);
        var next = current + delayMs;
        if (next > MaxEncodedDelayMs)
        {
            throw new Tsg809Exception($"{prefix}的连续延时合计超过 {MaxEncodedDelayMs} 毫秒");
        }

        previous[0] = next & 0xff;
        previous[1] = (next >> 8) & 0xff;
    }

    private static List<int> EncodeMacroSteps(IReadOnlyList<MacroStep> steps, string macroTitle)
    {
        var records = new List<int[]>();
        foreach (var step in steps)
        {
            if (step.Kind == MacroStepKind.Delay)
            {
                PushDelay(records, ClampInteger(step.DelayMs, 0, MaxEncodedDelayMs, 0), macroTitle);
                continue;
            }

            var delayMs = ClampInteger(step.DelayMs, 0, MaxEncodedDelayMs, 0);
            int baseValue;
            int encodedCode;
            if (step.Kind == MacroStepKind.Mouse)
            {
                if (!MouseMacroCodes.Contains(step.Code))
                {
                    throw new Tsg809Exception($"不支持的鼠标宏动作码：{step.Code}");
                }

                baseValue = 3;
                encodedCode = step.Code;
            }
            else
            {
                if (step.Code < 0 || step.Code > 255)
                {
                    throw new Tsg809Exception($"不支持的键盘宏用途码：{step.Code}");
                }

                if (step.Code >= 224)
                {
                    if (step.Code > 231)
                    {
                        throw new Tsg809Exception($"修饰键用途码必须在 224–231 之间：{step.Code}");
                    }

                    baseValue = 1;
                    encodedCode = 1 << (step.Code - 224);
                }
                else
                {
                    baseValue = 2;
                    encodedCode = step.Code;
                }
            }

            records.Add(
            [
                delayMs & 0xff,
                (delayMs >> 8) & 0xff,
                baseValue | (step.Down ? 0x40 : 0),
                encodedCode,
            ]);
        }

        if (records.Count == 0)
        {
            return [];
        }

        foreach (var record in records)
        {
            var delayMs = record[0] | (record[1] << 8);
            if (delayMs == 0)
            {
                record[0] = 2;
                record[1] = 0;
            }
        }

        records[^1][2] |= 0x80;
        var flat = new List<int>(records.Count * 4);
        foreach (var record in records)
        {
            flat.AddRange(record);
        }

        return flat;
    }

    public static int[] SerializeMacroStorage(IReadOnlyList<MouseMacro> macros)
    {
        if (macros.Count > MaxMacroCount)
        {
            throw new Tsg809Exception($"宏数量不能超过 {MaxMacroCount} 个");
        }

        var table = new int[64];
        var actionBytes = new List<int>();
        for (var index = 0; index < macros.Count; index++)
        {
            var encoded = EncodeMacroSteps(macros[index].Steps ?? [], macros[index].Title ?? "");
            if (encoded.Count == 0)
            {
                table[index * 2] = MacroTableSize;
                table[index * 2 + 1] = 0;
                continue;
            }

            var offset = MacroDataOffset + actionBytes.Count;
            if (offset > 0xffff)
            {
                throw new Tsg809Exception("宏存储偏移超出 16 位范围");
            }

            table[index * 2] = offset & 0xff;
            table[index * 2 + 1] = (offset >> 8) & 0xff;
            actionBytes.AddRange(encoded);
        }

        var storage = new List<int>(table.Length + 4 + actionBytes.Count);
        storage.AddRange(table);
        storage.AddRange([0x00, 0x00, 0x80, 0x00]);
        storage.AddRange(actionBytes);
        if (storage.Count > MacroStorageSize)
        {
            throw new Tsg809Exception("宏总占用超过设备存储上限");
        }

        return storage.ToArray();
    }

    public static List<EncodedCommand> BuildMacroReadCommands()
    {
        var commands = new List<EncodedCommand>();
        for (var offset = 0; offset < MacroStorageSize; offset += MacroChunkSize)
        {
            var length = Math.Min(MacroChunkSize, MacroStorageSize - offset);
            commands.Add(Command(
                MacroReportId,
                [0x0c, length, offset & 0xff, (offset >> 8) & 0xff],
                $"读取宏存储 {offset}-{offset + length - 1}"));
        }

        return commands;
    }

    public static List<EncodedCommand> BuildMacroWriteCommands(IReadOnlyList<MouseMacro> macros)
    {
        var storage = SerializeMacroStorage(macros);
        var commands = new List<EncodedCommand>();
        for (var offset = 0; offset < storage.Length; offset += MacroChunkSize)
        {
            var length = Math.Min(MacroChunkSize, storage.Length - offset);
            var body = new List<int>(4 + length)
            {
                length,
                offset & 0xff,
                (offset >> 8) & 0xff,
                0,
            };
            for (var index = 0; index < length; index++)
            {
                body.Add(storage[offset + index]);
            }

            var checksum = 0;
            foreach (var value in body)
            {
                checksum = (checksum + value) & 0xff;
            }

            var header = new List<int> { 0x55, 0x0d, 0x00, checksum };
            header.AddRange(body);
            commands.Add(Command(
                CommandReportId,
                header.ToArray(),
                $"写入宏数据 @{offset}"));
        }

        commands.Add(Command(
            CommandReportId,
            [0x55, 0x10, 0xa5, 0x22, 0x00, 0x00, 0x00, 0x05],
            "提交宏数据"));
        return commands;
    }

    // ------------------------------------------------------------------ 宏存储解析

    public static List<MouseMacro> ParseMacroStorage(IReadOnlyList<int> chunks, IReadOnlyList<MouseMacro> macros)
        => ParseMacroStorageCore(chunks, null, macros);

    public static List<MouseMacro> ParseMacroStorage(IReadOnlyList<IReadOnlyList<int>> chunks, IReadOnlyList<MouseMacro> macros)
        => ParseMacroStorageCore(null, chunks, macros);

    private static List<MouseMacro> ParseMacroStorageCore(IReadOnlyList<int>? flat, IReadOnlyList<IReadOnlyList<int>>? nested, IReadOnlyList<MouseMacro> macros)
    {
        var flattened = new List<int>();
        if (nested is not null)
        {
            foreach (var chunk in nested)
            {
                if (chunk is null)
                {
                    continue;
                }

                foreach (var value in chunk)
                {
                    flattened.Add(ByteOf(value));
                }
            }
        }
        else if (flat is not null)
        {
            foreach (var value in flat)
            {
                flattened.Add(ByteOf(value));
            }
        }

        var storage = flattened.Count > MacroStorageSize ? flattened.GetRange(0, MacroStorageSize) : flattened;
        var offsets = new int[MaxMacroCount];
        for (var index = 0; index < MaxMacroCount; index++)
        {
            offsets[index] = storage.Count >= index * 2 + 2
                ? U16Le(storage[index * 2], storage[index * 2 + 1])
                : 0;
        }

        var highestPresent = -1;
        for (var index = 0; index < offsets.Length; index++)
        {
            var offset = offsets[index];
            if (offset >= MacroDataOffset && offset < storage.Count)
            {
                highestPresent = Math.Max(highestPresent, index);
            }
        }

        var count = Math.Min(MaxMacroCount, Math.Max(macros.Count, highestPresent + 1));
        var parsed = new List<MouseMacro>();
        for (var index = 0; index < count; index++)
        {
            var supplied = index < macros.Count ? macros[index] : null;
            var id = !string.IsNullOrEmpty(supplied?.Id) ? supplied!.Id : $"macro-{index + 1}";
            var title = !string.IsNullOrEmpty(supplied?.Title) ? supplied!.Title : $"宏 {index + 1}";
            var offset = offsets[index];
            var steps = new List<MacroStep>();
            if (offset >= MacroDataOffset && offset < storage.Count && offset != MacroTableSize)
            {
                var end = storage.Count;
                for (var next = index + 1; next < MaxMacroCount; next++)
                {
                    var candidate = offsets[next];
                    if (candidate >= MacroDataOffset && candidate > offset && candidate <= storage.Count)
                    {
                        end = candidate;
                        break;
                    }
                }

                var stepIndex = 0;
                for (var position = offset; position + 3 < end; position += 4)
                {
                    var record = new[] { storage[position], storage[position + 1], storage[position + 2], storage[position + 3] };
                    if (record[2] == 0 && record[3] == 0)
                    {
                        break;
                    }

                    var step = MacroStepFromRecord(id, stepIndex, record);
                    if (step is null)
                    {
                        break;
                    }

                    steps.Add(step);
                    var delayMs = record[0] | (record[1] << 8);
                    if (delayMs > 0 && delayMs != 2)
                    {
                        steps.Add(new MacroStep
                        {
                            Id = $"{id}-delay-{stepIndex + 1}",
                            Kind = MacroStepKind.Delay,
                            Code = 0,
                            Down = false,
                            DelayMs = delayMs,
                            Label = $"延时 {delayMs} ms",
                        });
                    }

                    stepIndex++;
                    if ((record[2] & 0x80) != 0)
                    {
                        break;
                    }
                }
            }

            parsed.Add(new MouseMacro { Id = id, Title = title, Steps = steps });
        }

        return parsed;
    }

    private static MacroStep? MacroStepFromRecord(string macroId, int stepIndex, int[] record)
    {
        var flags = record[2];
        var rawCode = record[3];
        var baseValue = flags & 0x03;
        var down = (flags & 0x40) != 0;
        if (baseValue == 3)
        {
            return new MacroStep
            {
                Id = $"{macroId}-step-{stepIndex}",
                Kind = MacroStepKind.Mouse,
                Code = rawCode,
                Down = down,
                DelayMs = 0,
                Label = $"鼠标按键 {rawCode}",
            };
        }

        if (baseValue == 2)
        {
            return new MacroStep
            {
                Id = $"{macroId}-step-{stepIndex}",
                Kind = MacroStepKind.Keyboard,
                Code = rawCode,
                Down = down,
                DelayMs = 0,
                Label = $"键盘 HID {rawCode}",
            };
        }

        if (baseValue == 1)
        {
            if (rawCode == 0 || (rawCode & (rawCode - 1)) != 0)
            {
                return null;
            }

            var modifierOffset = Math.Log2(rawCode);
            var code = 224 + (int)modifierOffset;
            if (code > 231)
            {
                return null;
            }

            return new MacroStep
            {
                Id = $"{macroId}-step-{stepIndex}",
                Kind = MacroStepKind.Keyboard,
                Code = code,
                Down = down,
                DelayMs = 0,
                Label = $"键盘 HID {code}",
            };
        }

        return null;
    }
}
