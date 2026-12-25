using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>
/// 读取旧版 JZM7 驱动（%APPDATA%\JZM7Driver\A10NearLink\configs）的配置档案（移植自 main/legacy.ts）。
/// </summary>
public static class LegacyImport
{
    private static readonly Regex ProfileDirPattern = new("^Profile\\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, string> FriendlyTitles = new()
    {
        ["button_left"] = "鼠标左键",
        ["button_right"] = "鼠标右键",
        ["button_middle"] = "鼠标中键",
        ["button_forward"] = "前进",
        ["button_backward"] = "后退",
        ["button_dpi"] = "DPI 键",
        ["button_copy"] = "复制",
        ["button_paste"] = "粘贴",
        ["button_play"] = "播放/暂停",
        ["button_vol_down"] = "音量减",
        ["button_vol_up"] = "音量加",
        ["button_vol_mute"] = "静音",
        ["button_player"] = "播放器",
        ["button_previous"] = "上一曲",
        ["button_next"] = "下一曲",
        ["button_email"] = "邮件",
        ["button_calculator"] = "计算器",
        ["button_none"] = "无动作",
        ["button_custom"] = "组合键",
    };

    public static string LegacyConfigRoot() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "JZM7Driver",
        "A10NearLink",
        "configs");

    public static Task<MouseState?> ReadLegacyStateAsync(string? root = null)
        => Task.Run(() => ReadLegacyState(root));

    public static MouseState? ReadLegacyState(string? root = null)
    {
        var configRoot = root ?? LegacyConfigRoot();
        if (!Directory.Exists(configRoot))
        {
            return null;
        }

        List<string> entries;
        try
        {
            entries = Directory.EnumerateDirectories(configRoot)
                .Select(path => Path.GetFileName(path))
                .Where(name => ProfileDirPattern.IsMatch(name))
                .OrderBy(name => name, NaturalComparer.Instance)
                .ToList();
        }
        catch
        {
            return null;
        }

        if (entries.Count == 0)
        {
            return null;
        }

        var profiles = new List<MouseProfile>();
        foreach (var entry in entries)
        {
            var digits = new string(entry.Where(char.IsDigit).ToArray());
            if (!int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
            {
                continue;
            }

            var user = ReadJsonFile(Path.Combine(configRoot, entry, "user.json"));
            if (user is not { ValueKind: JsonValueKind.Object })
            {
                continue;
            }

            profiles.Add(ParseProfile(user.Value, index));
        }

        if (profiles.Count == 0)
        {
            return null;
        }

        var module = ReadJsonFile(Path.Combine(configRoot, "module.json"));
        string active = profiles[0].Id;
        if (module is { ValueKind: JsonValueKind.Object } moduleObject)
        {
            var moduleValue = JsValue.Get(moduleObject, "module");
            if (moduleValue is { ValueKind: not JsonValueKind.Null })
            {
                active = JsValue.ToJsString(moduleValue);
            }
        }

        return new MouseState
        {
            Version = 1,
            ActiveProfileId = profiles.Any(profile => profile.Id == active) ? active : profiles[0].Id,
            Profiles = profiles,
            LegacyImported = true,
        };
    }

    private static MouseProfile ParseProfile(JsonElement source, int index)
    {
        var fallback = Jzm7Protocol.CreateDefaultProfile(index);
        var input = new JsonObject
        {
            ["id"] = index.ToString(CultureInfo.InvariantCulture),
            ["name"] = $"配置 {index}",
        };

        CopyNumber(source, "rateIndex", input);
        CopyNumber(source, "dpiIndex", input);
        CopyNumber(source, "levelIndex", input);
        CopyNumber(source, "lodIndex", input);
        CopyNumber(source, "debounceIndex", input);
        // 与原实现一致：Number(source.batteryLed) !== 0（字段缺失时 NaN !== 0 为 true）。
        input["batteryLed"] = !(JsValue.TryNumber(JsValue.Get(source, "batteryLed"), out var led) && led == 0);
        input["wakeUp"] = !(JsValue.TryNumber(JsValue.Get(source, "wakeUp"), out var wake) && wake == 0);
        input["sensitivities"] = ParseSensitivities(JsValue.Get(source, "mousesensitys"));
        input["bindings"] = ParseBindings(source);
        input["macros"] = ParseMacros(JsValue.Get(source, "mousemacro"));
        input["presetTexts"] = ParsePresetTexts(JsValue.Get(source, "mousepresettext"));

        var element = Jzm7Json.ToElement(input);
        return Jzm7Protocol.SanitizeProfile(element, fallback);
    }

    private static void CopyNumber(JsonElement source, string name, JsonObject target)
    {
        if (JsValue.TryNumber(JsValue.Get(source, name), out var number) && !double.IsNaN(number) && !double.IsInfinity(number))
        {
            target[name] = number;
        }
    }

    private static JsonArray ParseSensitivities(JsonElement? value)
    {
        var parsed = ParseJsonString(value);
        var result = new List<JsonNode?>();
        if (parsed is not { ValueKind: JsonValueKind.Array } array)
        {
            return new JsonArray();
        }

        int index = 0;
        foreach (var raw in array.EnumerateArray())
        {
            var sensitivity = ObjectOf(raw);
            double number = JsValue.TryNumber(JsValue.Get(sensitivity, "value"), out var n) && !double.IsNaN(n) && !double.IsInfinity(n) ? n : 0;
            if (number == 0)
            {
                number = 0;
            }

            var color = JsValue.AsString(JsValue.Get(sensitivity, "color")) ?? "#FFFFFF";
            result.Add(new JsonObject
            {
                ["level"] = index + 1,
                ["value"] = number,
                ["color"] = color,
            });
            index++;
        }

        return new JsonArray(result.ToArray());
    }

    private static JsonObject ParseBindings(JsonElement raw)
    {
        var bindings = new JsonObject();
        foreach (var id in MouseButtonIds.All)
        {
            var source = JsValue.Get(raw, id);
            if (source is not { ValueKind: JsonValueKind.Object } sourceObject || !sourceObject.EnumerateObject().Any())
            {
                continue;
            }

            var code = JsValue.AsString(JsValue.Get(sourceObject, "code"));
            var macroId = JsValue.AsString(JsValue.Get(sourceObject, "macro_id"));
            var loopCount = JsValue.AsString(JsValue.Get(sourceObject, "macro_loop_count"));
            var title = FriendlyTitle(JsValue.Get(sourceObject, "title"), id);
            bindings[id] = new JsonObject
            {
                ["id"] = id,
                ["title"] = title,
                ["code"] = !string.IsNullOrEmpty(code) ? code : "ffffff",
                ["macroId"] = macroId ?? "",
                ["macroLoopCount"] = loopCount ?? "0",
            };
        }

        return bindings;
    }

    private static string FriendlyTitle(JsonElement? value, string fallback)
    {
        var title = JsValue.AsString(value) ?? fallback;
        return FriendlyTitles.TryGetValue(title, out var friendly) ? friendly : title;
    }

    private static JsonArray ParseMacros(JsonElement? value)
    {
        var parsed = ParseJsonString(value);
        var result = new JsonArray();
        if (parsed is not { ValueKind: JsonValueKind.Array } array)
        {
            return result;
        }

        long now = Jzm7Json.NowMs();
        int index = 0;
        foreach (var raw in array.EnumerateArray())
        {
            var macro = ObjectOf(raw);
            var rawId = JsValue.AsString(JsValue.Get(macro, "id"));
            var rawTitle = JsValue.AsString(JsValue.Get(macro, "title"));
            var trimmedTitle = rawTitle?.Trim() ?? "";
            var steps = ParseMacroSteps(JsValue.Get(macro, "MacroInfos"));
            if (steps.Count > 0)
            {
                result.Add(new JsonObject
                {
                    ["id"] = !string.IsNullOrEmpty(rawId) ? rawId : $"{now}-{index}",
                    ["title"] = trimmedTitle.Length > 0 ? trimmedTitle : $"宏 {index + 1}",
                    ["steps"] = new JsonArray(steps.Select(step => (JsonNode)new JsonObject
                    {
                        ["delayMs"] = step.DelayMs,
                        ["down"] = step.Down,
                        ["label"] = step.Label,
                        ["windowsKeyCode"] = step.WindowsKeyCode,
                    }).ToArray()),
                    ["loopCount"] = 0,
                });
            }

            index++;
        }

        return result;
    }

    private static List<MacroStep> ParseMacroSteps(JsonElement? value)
    {
        var steps = new List<MacroStep>();
        foreach (var entry in JsValue.ArrayItems(value))
        {
            if (entry.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var step = KeyboardMap.ParseLegacyMacroStep(entry.GetString() ?? "");
            if (step != null)
            {
                steps.Add(step);
            }
        }

        return steps;
    }

    private static JsonArray ParsePresetTexts(JsonElement? value)
    {
        var parsed = ParseJsonString(value);
        var result = new JsonArray();
        if (parsed is not { ValueKind: JsonValueKind.Array } array)
        {
            return result;
        }

        long now = Jzm7Json.NowMs();
        int index = 0;
        foreach (var raw in array.EnumerateArray())
        {
            var preset = ObjectOf(raw);
            var rawId = JsValue.AsString(JsValue.Get(preset, "id"));
            var rawTitle = JsValue.AsString(JsValue.Get(preset, "title"));
            var trimmedTitle = rawTitle?.Trim() ?? "";
            var title = trimmedTitle.Length > 0 ? trimmedTitle : $"文本 {index + 1}";
            var content = JsValue.AsString(JsValue.Get(preset, "content")) ?? "";
            if (title.Length > 0)
            {
                result.Add(new JsonObject
                {
                    ["id"] = !string.IsNullOrEmpty(rawId) ? rawId : $"{now}-{index}",
                    ["title"] = title,
                    ["content"] = content,
                });
            }

            index++;
        }

        return result;
    }

    private static JsonElement? ObjectOf(JsonElement raw)
        => raw.ValueKind == JsonValueKind.Object ? raw : null;

    private static JsonElement? ParseJsonString(JsonElement? value)
    {
        var text = JsValue.AsString(value);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }

    private static JsonElement? ReadJsonFile(string path)
    {
        try
        {
            var text = File.ReadAllText(path);
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>自然排序：Profile2 排在 Profile10 前面（等价于 localeCompare numeric）。</summary>
    private sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x == null)
            {
                return -1;
            }

            if (y == null)
            {
                return 1;
            }

            int xi = 0, yi = 0;
            while (xi < x.Length && yi < y.Length)
            {
                if (char.IsDigit(x[xi]) && char.IsDigit(y[yi]))
                {
                    int xStart = xi, yStart = yi;
                    while (xi < x.Length && char.IsDigit(x[xi]))
                    {
                        xi++;
                    }

                    while (yi < y.Length && char.IsDigit(y[yi]))
                    {
                        yi++;
                    }

                    var xNumber = x[xStart..xi].TrimStart('0');
                    var yNumber = y[yStart..yi].TrimStart('0');
                    if (xNumber.Length != yNumber.Length)
                    {
                        return xNumber.Length.CompareTo(yNumber.Length);
                    }

                    int numberCompare = string.CompareOrdinal(xNumber, yNumber);
                    if (numberCompare != 0)
                    {
                        return numberCompare;
                    }

                    continue;
                }

                int charCompare = char.ToUpperInvariant(x[xi]).CompareTo(char.ToUpperInvariant(y[yi]));
                if (charCompare != 0)
                {
                    return charCompare;
                }

                xi++;
                yi++;
            }

            return (x.Length - xi).CompareTo(y.Length - yi);
        }
    }
}
