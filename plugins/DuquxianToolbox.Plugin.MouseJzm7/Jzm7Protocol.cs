using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>
/// JZM7 配置档案的默认值、清洗、校验与写入计划生成（移植自 shared/protocol.ts）。
/// 所有清洗逻辑以 JSON 形状的输入为准，保证对旧配置/损坏数据的容错与原实现完全一致。
/// </summary>
public static class Jzm7Protocol
{
    public static readonly int[] PollingRates = { 125, 250, 500, 1000 };
    public static readonly int[] DebounceValues = { 2, 4, 8 };

    public static readonly IReadOnlyList<MouseSensitivity> DefaultSensitivities = new[]
    {
        new MouseSensitivity { Level = 1, Value = 400, Color = "#FF0000" },
        new MouseSensitivity { Level = 2, Value = 800, Color = "#FFFF00" },
        new MouseSensitivity { Level = 3, Value = 1600, Color = "#0000FF" },
        new MouseSensitivity { Level = 4, Value = 2400, Color = "#00FF00" },
        new MouseSensitivity { Level = 5, Value = 3200, Color = "#00FFFF" },
        new MouseSensitivity { Level = 6, Value = 5000, Color = "#3815FB" },
        new MouseSensitivity { Level = 7, Value = 12000, Color = "#FF8000" },
    };

    private static readonly Dictionary<string, string> DefaultCodes = new()
    {
        [MouseButtonIds.Left] = "040100",
        [MouseButtonIds.Right] = "040200",
        [MouseButtonIds.WheelClick] = "040400",
        [MouseButtonIds.Key4] = "040800",
        [MouseButtonIds.Key5] = "041000",
        [MouseButtonIds.DpiKey] = "ffffff",
    };

    private static readonly Dictionary<string, string> DefaultTitles = new()
    {
        [MouseButtonIds.Left] = "鼠标左键",
        [MouseButtonIds.Right] = "鼠标右键",
        [MouseButtonIds.WheelClick] = "鼠标中键",
        [MouseButtonIds.Key4] = "后退",
        [MouseButtonIds.Key5] = "前进",
        [MouseButtonIds.DpiKey] = "DPI 键",
    };

    private const int MacroChunkBytes = 55;

    private static readonly Regex ColorPattern = new("^#[0-9A-F]{6}$", RegexOptions.CultureInvariant);

    private static ButtonBinding CreateBinding(string id) => new()
    {
        Id = id,
        Title = DefaultTitles[id],
        Code = DefaultCodes[id],
        MacroId = "",
        MacroLoopCount = "0",
    };

    public static MouseProfile CreateDefaultProfile(int index) => new()
    {
        Id = index.ToString(CultureInfo.InvariantCulture),
        Name = $"配置 {index}",
        RateIndex = 3,
        DpiIndex = 2,
        LevelIndex = 4,
        LodIndex = 0,
        DebounceIndex = 1,
        BatteryLed = false,
        WakeUp = false,
        Sensitivities = DefaultSensitivities.Select(item => item.Clone()).ToList(),
        Bindings = MouseButtonIds.All.ToDictionary(id => id, CreateBinding),
        Macros = new List<MouseMacro>(),
        PresetTexts = new List<MousePresetText>(),
    };

    public static MouseState CreateDefaultState() => new()
    {
        Version = 1,
        ActiveProfileId = "1",
        Profiles = new[] { 1, 2, 3 }.Select(CreateDefaultProfile).ToList(),
        LegacyImported = false,
    };

    private static int ClampInteger(JsonElement? value, int min, int max, int fallback)
    {
        if (!JsValue.TryNumber(value, out var number) || double.IsNaN(number) || double.IsInfinity(number))
        {
            return fallback;
        }

        var rounded = Math.Round(number, MidpointRounding.AwayFromZero);
        if (rounded <= min)
        {
            return min;
        }

        if (rounded >= max)
        {
            return max;
        }

        return (int)rounded;
    }

    private static string NormalizeColor(JsonElement? value, string fallback)
    {
        var normalized = (JsValue.AsString(value) ?? "").Trim().ToUpperInvariant();
        return ColorPattern.IsMatch(normalized) ? normalized : fallback;
    }

    private static string NormalizeColorText(string? value, string fallback)
    {
        var normalized = (value ?? "").Trim().ToUpperInvariant();
        return ColorPattern.IsMatch(normalized) ? normalized : fallback;
    }

    /// <summary>把任意 JSON 对象清洗成合法档案；缺失/非法字段回退到 fallback（或默认值）。</summary>
    public static MouseProfile SanitizeProfile(JsonElement? input, MouseProfile fallback)
    {
        var inputSensitivities = JsValue.Get(input, "sensitivities");
        var sensArray = JsValue.ArrayItems(inputSensitivities);
        var sensitivities = new List<MouseSensitivity>(7);
        for (int index = 0; index < 7; index++)
        {
            JsonElement? source = index < sensArray.Count && sensArray[index].ValueKind == JsonValueKind.Object
                ? sensArray[index]
                : null;
            var baseSens = index < fallback.Sensitivities.Count && fallback.Sensitivities[index] != null
                ? fallback.Sensitivities[index]
                : DefaultSensitivities[index];
            sensitivities.Add(new MouseSensitivity
            {
                Level = index + 1,
                Value = ClampInteger(JsValue.Get(source, "value"), 100, 12000, baseSens.Value),
                Color = NormalizeColor(JsValue.Get(source, "color"), baseSens.Color),
            });
        }

        var bindingsInput = JsValue.Get(input, "bindings");
        var bindings = new Dictionary<string, ButtonBinding>(StringComparer.Ordinal);
        foreach (var id in MouseButtonIds.All)
        {
            var sourceElement = JsValue.Get(bindingsInput, id);
            JsonElement? source = sourceElement is { ValueKind: JsonValueKind.Object } ? sourceElement : null;
            var baseBinding = fallback.Bindings.TryGetValue(id, out var existing) && existing != null
                ? existing
                : CreateBinding(id);
            var title = JsValue.AsString(JsValue.Get(source, "title"));
            var codeString = JsValue.AsString(JsValue.Get(source, "code"));
            var macroId = JsValue.AsString(JsValue.Get(source, "macroId"));
            var loopCount = JsValue.AsString(JsValue.Get(source, "macroLoopCount"));
            var normalizedCode = KeyboardMap.NormalizeHex(codeString ?? baseBinding.Code);
            bindings[id] = new ButtonBinding
            {
                Id = id,
                Title = title != null ? Jzm7Json.Slice(title, 80) : baseBinding.Title,
                Code = normalizedCode.Length > 0 ? normalizedCode : "ffffff",
                MacroId = macroId != null ? Jzm7Json.Slice(macroId, 80) : baseBinding.MacroId,
                MacroLoopCount = loopCount != null ? Jzm7Json.Slice(loopCount, 8) : baseBinding.MacroLoopCount,
            };
        }

        var macros = new List<MouseMacro>();
        if (JsValue.Get(input, "macros") is { ValueKind: JsonValueKind.Array } macrosElement)
        {
            long now = Jzm7Json.NowMs();
            int macroCount = Math.Min(macrosElement.GetArrayLength(), 100);
            for (int index = 0; index < macroCount; index++)
            {
                var rawMacro = macrosElement[index];
                JsonElement? macro = rawMacro.ValueKind == JsonValueKind.Object ? rawMacro : null;
                var steps = new List<MacroStep>();
                if (JsValue.Get(macro, "steps") is { ValueKind: JsonValueKind.Array } stepsElement)
                {
                    int stepCount = Math.Min(stepsElement.GetArrayLength(), 500);
                    for (int stepIndex = 0; stepIndex < stepCount; stepIndex++)
                    {
                        var rawStep = stepsElement[stepIndex];
                        JsonElement? step = rawStep.ValueKind == JsonValueKind.Object ? rawStep : null;
                        var label = JsValue.AsString(JsValue.Get(step, "label"));
                        steps.Add(new MacroStep
                        {
                            DelayMs = ClampInteger(JsValue.Get(step, "delayMs"), 0, 60000, 0),
                            Down = JsValue.IsTruthy(JsValue.Get(step, "down")),
                            Label = label != null ? Jzm7Json.Slice(label, 40) : "Key",
                            WindowsKeyCode = ClampInteger(JsValue.Get(step, "windowsKeyCode"), 0, 255, 0),
                        });
                    }
                }

                var rawId = JsValue.AsString(JsValue.Get(macro, "id"));
                var rawTitle = JsValue.AsString(JsValue.Get(macro, "title"));
                var trimmedTitle = rawTitle?.Trim() ?? "";
                macros.Add(new MouseMacro
                {
                    Id = !string.IsNullOrEmpty(rawId)
                        ? Jzm7Json.Slice(rawId, 80)
                        : (now + index).ToString(CultureInfo.InvariantCulture),
                    Title = trimmedTitle.Length > 0 ? Jzm7Json.Slice(trimmedTitle, 40) : $"宏 {index + 1}",
                    Steps = steps,
                    LoopCount = ClampInteger(JsValue.Get(macro, "loopCount"), 0, 0xffff, 0),
                });
            }
        }

        var presetTexts = new List<MousePresetText>();
        if (JsValue.Get(input, "presetTexts") is { ValueKind: JsonValueKind.Array } presetsElement)
        {
            long now = Jzm7Json.NowMs();
            int presetCount = Math.Min(presetsElement.GetArrayLength(), 100);
            for (int index = 0; index < presetCount; index++)
            {
                var rawPreset = presetsElement[index];
                JsonElement? preset = rawPreset.ValueKind == JsonValueKind.Object ? rawPreset : null;
                var rawId = JsValue.AsString(JsValue.Get(preset, "id"));
                var rawTitle = JsValue.AsString(JsValue.Get(preset, "title"));
                var trimmedTitle = rawTitle?.Trim() ?? "";
                var content = JsValue.AsString(JsValue.Get(preset, "content"));
                presetTexts.Add(new MousePresetText
                {
                    Id = !string.IsNullOrEmpty(rawId)
                        ? Jzm7Json.Slice(rawId, 80)
                        : (now + index).ToString(CultureInfo.InvariantCulture),
                    Title = trimmedTitle.Length > 0 ? Jzm7Json.Slice(trimmedTitle, 40) : $"文本 {index + 1}",
                    Content = content != null ? Jzm7Json.Slice(content, 10000) : "",
                });
            }
        }

        var nameInput = JsValue.AsString(JsValue.Get(input, "name"));
        var trimmedName = nameInput?.Trim() ?? "";

        return new MouseProfile
        {
            Id = fallback.Id,
            Name = trimmedName.Length > 0 ? Jzm7Json.Slice(trimmedName, 30) : fallback.Name,
            RateIndex = ClampInteger(JsValue.Get(input, "rateIndex"), 0, 3, fallback.RateIndex),
            DpiIndex = ClampInteger(JsValue.Get(input, "dpiIndex"), 0, 6, fallback.DpiIndex),
            LevelIndex = ClampInteger(JsValue.Get(input, "levelIndex"), 0, 4, fallback.LevelIndex),
            LodIndex = ClampInteger(JsValue.Get(input, "lodIndex"), 0, 1, fallback.LodIndex),
            DebounceIndex = ClampInteger(JsValue.Get(input, "debounceIndex"), 0, 2, fallback.DebounceIndex),
            BatteryLed = JsValue.IsTruthy(JsValue.Get(input, "batteryLed")),
            WakeUp = JsValue.IsTruthy(JsValue.Get(input, "wakeUp")),
            Sensitivities = sensitivities,
            Bindings = bindings,
            Macros = macros,
            PresetTexts = presetTexts,
        };
    }

    /// <summary>对象形式的清洗重载：先按当前模型序列化为 JSON 再走同一套清洗规则。</summary>
    public static MouseProfile SanitizeProfile(MouseProfile input, MouseProfile fallback)
        => SanitizeProfile(Jzm7Json.ToElement(input), fallback);

    public static byte[] HexBytes(string value)
    {
        var normalized = KeyboardMap.NormalizeHex(value);
        var even = normalized.Length % 2 == 0 ? normalized : normalized + "0";
        var bytes = new byte[even.Length / 2];
        for (int index = 0; index < bytes.Length; index++)
        {
            bytes[index] = byte.Parse(even.AsSpan(index * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        return bytes;
    }

    public static byte[] EncodeMacro(MouseMacro macro)
    {
        var bytes = new List<byte>();
        foreach (var step in macro.Steps)
        {
            bytes.AddRange(KeyboardMap.MacroCode(step.WindowsKeyCode, step.Down, step.DelayMs));
        }

        return bytes.ToArray();
    }

    public static List<string> ValidateProfileForApply(MouseProfile profile)
    {
        var errors = new List<string>();
        var checkedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in new[] { MouseButtonIds.Key4, MouseButtonIds.Key5 })
        {
            if (!profile.Bindings.TryGetValue(id, out var binding) || binding == null)
            {
                continue;
            }

            if (!binding.Code.StartsWith("10", StringComparison.Ordinal))
            {
                continue;
            }

            var macro = profile.Macros.FirstOrDefault(candidate => candidate.Id == binding.MacroId || candidate.Title == binding.Title);
            if (macro == null || macro.Steps.Count == 0 || checkedIds.Contains(macro.Id))
            {
                continue;
            }

            checkedIds.Add(macro.Id);
            if (MacroAsShortcut(macro) != null)
            {
                continue;
            }

            int length = EncodeMacro(macro).Length;
            if (length > 255)
            {
                errors.Add($"宏“{macro.Title}”超出长度上限，请精简步骤");
            }
        }

        return errors;
    }

    private static int? ModifierMask(int keyCode) => keyCode switch
    {
        91 => 0x08,
        92 => 0x80,
        160 => 0x02,
        161 => 0x20,
        162 => 0x01,
        163 => 0x10,
        164 => 0x04,
        165 => 0x40,
        _ => null,
    };

    /// <summary>如果宏恰好是“修饰键按下 + 键按下 + 键抬起 + 修饰键抬起”，返回可直接写入的 3 字节组合键。</summary>
    public static string? MacroAsShortcut(MouseMacro macro)
    {
        if (macro.Steps.Count != 4)
        {
            return null;
        }

        var modifierDown = macro.Steps[0];
        var keyDown = macro.Steps[1];
        var keyUp = macro.Steps[2];
        var modifierUp = macro.Steps[3];
        if (!modifierDown.Down || !keyDown.Down || keyUp.Down || modifierUp.Down
            || modifierDown.WindowsKeyCode != modifierUp.WindowsKeyCode
            || keyDown.WindowsKeyCode != keyUp.WindowsKeyCode)
        {
            return null;
        }

        var mask = ModifierMask(modifierDown.WindowsKeyCode);
        var usage = KeyboardMap.HidUsageForWindowsKey(keyDown.WindowsKeyCode);
        if (mask == null || usage == null)
        {
            return null;
        }

        return $"05{mask.Value:X2}{usage.Value:X2}";
    }

    public static List<DeviceCommand> BuildPerformancePlan(MouseProfile profile)
    {
        int activeIndex = Math.Max(0, Math.Min(profile.DpiIndex, profile.LevelIndex + 1));
        int levelCount = profile.LevelIndex + 2;
        var dpiBytes = new List<byte> { (byte)(activeIndex + 1) };
        for (int index = 0; index < 7; index++)
        {
            if (index < levelCount)
            {
                int value = index < profile.Sensitivities.Count && profile.Sensitivities[index] != null
                    ? profile.Sensitivities[index].Value
                    : DefaultSensitivities[index].Value;
                value = Math.Max(100, Math.Min(12000, value));
                dpiBytes.Add((byte)((value / 50) & 0xff));
                dpiBytes.Add(0x00);
            }
            else
            {
                dpiBytes.Add(0x00);
                dpiBytes.Add(0x00);
            }
        }

        dpiBytes.Add(0x00);
        for (int index = 0; index < 7; index++)
        {
            dpiBytes.Add((byte)(index + 1));
        }

        for (int index = 0; index < 7; index++)
        {
            if (index < levelCount)
            {
                string? rawColor = index < profile.Sensitivities.Count && profile.Sensitivities[index] != null
                    ? profile.Sensitivities[index].Color
                    : null;
                string value = NormalizeColorText(rawColor, DefaultSensitivities[index].Color);
                dpiBytes.Add(byte.Parse(value.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                dpiBytes.Add(byte.Parse(value.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                dpiBytes.Add(byte.Parse(value.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            }
            else
            {
                dpiBytes.Add(0x00);
                dpiBytes.Add(0x00);
                dpiBytes.Add(0x00);
            }
        }

        var dpiInner = new List<byte> { 0x44, (byte)dpiBytes.Count };
        dpiInner.AddRange(dpiBytes);

        byte lodValue = (byte)(profile.LodIndex > 0 ? 0x02 : 0x01);
        int debounce = profile.DebounceIndex >= 0 && profile.DebounceIndex < DebounceValues.Length ? DebounceValues[profile.DebounceIndex] : 4;
        int rate = profile.RateIndex < 0 ? 2 : profile.RateIndex;

        return new List<DeviceCommand>
        {
            new()
            {
                Type = "vendor",
                Label = "DPI",
                Payload = new byte[] { 0x01, (byte)dpiInner.Count }.Concat(dpiInner).ToArray(),
            },
            new() { Type = "vendor", Label = "LOD", Payload = new byte[] { 0x01, 0x03, 0x4c, 0x03, lodValue } },
            new() { Type = "vendor", Label = "防抖", Payload = new byte[] { 0x01, 0x03, 0x4e, 0x03, (byte)debounce } },
            new() { Type = "vendor", Label = "轮询率", Payload = new byte[] { 0x01, 0x03, 0x40, 0x03, (byte)rate } },
        };
    }

    public static List<DeviceCommand> BuildButtonPlan(MouseProfile profile)
    {
        var commands = new List<DeviceCommand>();
        int macroIndex = 0;
        foreach (var id in new[] { MouseButtonIds.Key4, MouseButtonIds.Key5 })
        {
            int position = MouseButtonIds.All.ToList().IndexOf(id) + 1;
            if (!profile.Bindings.TryGetValue(id, out var setting) || setting == null)
            {
                continue;
            }

            if (setting.Code.StartsWith("10", StringComparison.Ordinal))
            {
                var macro = profile.Macros.FirstOrDefault(candidate => candidate.Id == setting.MacroId || candidate.Title == setting.Title);
                if (macro != null && macro.Steps.Count > 0)
                {
                    var shortcut = MacroAsShortcut(macro);
                    if (shortcut != null)
                    {
                        var keycode = HexBytes(shortcut).ToList();
                        while (keycode.Count < 5)
                        {
                            keycode.Add(0);
                        }

                        commands.Add(new DeviceCommand
                        {
                            Type = "keymap",
                            Label = $"{macro.Title} 快捷键",
                            Index = position,
                            Code = keycode.ToArray(),
                        });
                        continue;
                    }

                    var bytes = EncodeMacro(macro);
                    for (int offset = 0; offset < bytes.Length; offset += MacroChunkBytes)
                    {
                        int end = Math.Min(offset + MacroChunkBytes, bytes.Length);
                        commands.Add(new DeviceCommand
                        {
                            Type = "macro",
                            Label = $"{macro.Title} {offset + 1}-{end}",
                            Index = macroIndex,
                            Offset = offset,
                            Total = bytes.Length,
                            Code = bytes[offset..end],
                        });
                    }

                    double parsedLoop = 0;
                    var loopText = (setting.MacroLoopCount ?? "").Trim();
                    if (loopText.Length > 0 && !double.TryParse(loopText, NumberStyles.Float, CultureInfo.InvariantCulture, out parsedLoop))
                    {
                        parsedLoop = 0;
                    }

                    double loopValue = parsedLoop != 0 ? parsedLoop : macro.LoopCount;
                    if (double.IsNaN(loopValue))
                    {
                        loopValue = 0;
                    }

                    int loop = (int)Math.Max(0, Math.Min(0xffff, loopValue));
                    var keycodeLoop = new byte[]
                    {
                        0x10,
                        (byte)(macroIndex & 0xff),
                        0x77,
                        (byte)((loop >> 8) & 0xff),
                        (byte)(loop & 0xff),
                    };
                    commands.Add(new DeviceCommand
                    {
                        Type = "keymap",
                        Label = $"{macro.Title} 按键槽",
                        Index = position,
                        Code = keycodeLoop,
                    });
                    macroIndex += 1;
                    continue;
                }

                commands.Add(new DeviceCommand
                {
                    Type = "keymap",
                    Label = $"{id} 默认",
                    Index = position,
                    Code = new byte[] { 0xff, 0xff, 0xff, 0x00, 0x00 },
                });
                continue;
            }

            string code = string.Equals(setting.Code, DefaultCodes[id], StringComparison.OrdinalIgnoreCase)
                ? "ffffff"
                : (setting.Code.Length > 0 ? setting.Code : "ffffff");
            var mapped = HexBytes(code).Take(5).ToList();
            while (mapped.Count < 5)
            {
                mapped.Add(0);
            }

            commands.Add(new DeviceCommand
            {
                Type = "keymap",
                Label = $"{id} 映射",
                Index = position,
                Code = mapped.ToArray(),
            });
        }

        return commands;
    }

    public static List<DeviceCommand> BuildApplyPlan(MouseProfile profile)
    {
        var plan = BuildPerformancePlan(profile);
        plan.AddRange(BuildButtonPlan(profile));
        return plan;
    }

    public static bool ProfileDataIsValid(MouseProfile profile)
        => profile.Id.Length > 0
            && profile.Bindings != null
            && MouseButtonIds.All.All(id => profile.Bindings.TryGetValue(id, out var binding) && binding != null)
            && profile.Sensitivities.Count >= 2;
}
