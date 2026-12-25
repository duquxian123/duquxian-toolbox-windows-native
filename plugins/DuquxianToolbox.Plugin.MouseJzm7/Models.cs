using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>六个鼠标按键的固定标识（与设备协议、旧版驱动配置一致）。</summary>
public static class MouseButtonIds
{
    public const string Left = "left";
    public const string Right = "right";
    public const string WheelClick = "wheel_click";
    public const string Key4 = "key_4";
    public const string Key5 = "key_5";
    public const string DpiKey = "dpi_key";

    /// <summary>顺序与设备按键槽位一致：left=1 … dpi_key=6。</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        Left, Right, WheelClick, Key4, Key5, DpiKey,
    };

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [Left] = "左键",
        [Right] = "右键",
        [WheelClick] = "滚轮中键",
        [Key4] = "后侧按键",
        [Key5] = "靠近滚轮按键",
        [DpiKey] = "DPI 键",
    };
}

public sealed class ButtonBinding
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("code")] public string Code { get; set; } = "";
    [JsonPropertyName("macroId")] public string MacroId { get; set; } = "";
    [JsonPropertyName("macroLoopCount")] public string MacroLoopCount { get; set; } = "0";

    public ButtonBinding Clone() => (ButtonBinding)MemberwiseClone();
}

public sealed class MouseSensitivity
{
    [JsonPropertyName("level")] public int Level { get; set; }
    [JsonPropertyName("value")] public int Value { get; set; }
    [JsonPropertyName("color")] public string Color { get; set; } = "#FFFFFF";

    public MouseSensitivity Clone() => (MouseSensitivity)MemberwiseClone();
}

public sealed class MacroStep
{
    [JsonPropertyName("delayMs")] public int DelayMs { get; set; }
    [JsonPropertyName("down")] public bool Down { get; set; }
    [JsonPropertyName("label")] public string Label { get; set; } = "Key";
    [JsonPropertyName("windowsKeyCode")] public int WindowsKeyCode { get; set; }

    public MacroStep Clone() => (MacroStep)MemberwiseClone();
}

public sealed class MouseMacro
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("steps")] public List<MacroStep> Steps { get; set; } = new();
    [JsonPropertyName("loopCount")] public int LoopCount { get; set; }

    public MouseMacro Clone() => new()
    {
        Id = Id,
        Title = Title,
        Steps = Steps.Select(step => step.Clone()).ToList(),
        LoopCount = LoopCount,
    };
}

public sealed class MousePresetText
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("content")] public string Content { get; set; } = "";

    public MousePresetText Clone() => (MousePresetText)MemberwiseClone();
}

/// <summary>一个配置档案（对应鼠标的 3 个板载配置之一）。</summary>
public sealed class MouseProfile
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("rateIndex")] public int RateIndex { get; set; }
    [JsonPropertyName("dpiIndex")] public int DpiIndex { get; set; }
    [JsonPropertyName("levelIndex")] public int LevelIndex { get; set; }
    [JsonPropertyName("lodIndex")] public int LodIndex { get; set; }
    [JsonPropertyName("debounceIndex")] public int DebounceIndex { get; set; }
    [JsonPropertyName("batteryLed")] public bool BatteryLed { get; set; }
    [JsonPropertyName("wakeUp")] public bool WakeUp { get; set; }
    [JsonPropertyName("sensitivities")] public List<MouseSensitivity> Sensitivities { get; set; } = new();
    [JsonPropertyName("bindings")] public Dictionary<string, ButtonBinding> Bindings { get; set; } = new();
    [JsonPropertyName("macros")] public List<MouseMacro> Macros { get; set; } = new();
    [JsonPropertyName("presetTexts")] public List<MousePresetText> PresetTexts { get; set; } = new();

    public MouseProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        RateIndex = RateIndex,
        DpiIndex = DpiIndex,
        LevelIndex = LevelIndex,
        LodIndex = LodIndex,
        DebounceIndex = DebounceIndex,
        BatteryLed = BatteryLed,
        WakeUp = WakeUp,
        Sensitivities = Sensitivities.Select(item => item.Clone()).ToList(),
        Bindings = Bindings.ToDictionary(pair => pair.Key, pair => pair.Value.Clone()),
        Macros = Macros.Select(macro => macro.Clone()).ToList(),
        PresetTexts = PresetTexts.Select(preset => preset.Clone()).ToList(),
    };
}

public sealed class MouseState
{
    [JsonPropertyName("version")] public int Version { get; set; } = 1;
    [JsonPropertyName("activeProfileId")] public string ActiveProfileId { get; set; } = "1";
    [JsonPropertyName("profiles")] public List<MouseProfile> Profiles { get; set; } = new();
    [JsonPropertyName("legacyImported")] public bool LegacyImported { get; set; }

    public MouseProfile? FindProfile(string id) => Profiles.FirstOrDefault(profile => profile.Id == id);

    public MouseState Clone() => new()
    {
        Version = Version,
        ActiveProfileId = ActiveProfileId,
        Profiles = Profiles.Select(profile => profile.Clone()).ToList(),
        LegacyImported = LegacyImported,
    };
}

public sealed class MouseDeviceStatus
{
    [JsonPropertyName("connected")] public bool Connected { get; set; }
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("product")] public string Product { get; set; } = "";
    [JsonPropertyName("manufacturer")] public string Manufacturer { get; set; } = "";
    [JsonPropertyName("serialNumber")] public string? SerialNumber { get; set; }
    [JsonPropertyName("battery")] public int? Battery { get; set; }
    [JsonPropertyName("workMode")] public int? WorkMode { get; set; }
    [JsonPropertyName("dpiIndex")] public int? DpiIndex { get; set; }
    [JsonPropertyName("firmware")] public string? Firmware { get; set; }
    [JsonPropertyName("raw")] public byte[] Raw { get; set; } = Array.Empty<byte>();
    [JsonPropertyName("readAt")] public long ReadAt { get; set; }
}

public sealed class MouseDeviceCandidate
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("product")] public string Product { get; set; } = "";
    [JsonPropertyName("manufacturer")] public string Manufacturer { get; set; } = "";
    [JsonPropertyName("serialNumber")] public string? SerialNumber { get; set; }
    [JsonPropertyName("vendorId")] public int VendorId { get; set; }
    [JsonPropertyName("productId")] public int ProductId { get; set; }
}

public sealed class ApplyResult
{
    [JsonPropertyName("message")] public string Message { get; set; } = "";
    [JsonPropertyName("commandCount")] public int CommandCount { get; set; }
}

/// <summary>写入设备的一条命令（vendor 厂商指令 / keymap 按键映射 / macro 宏数据分片）。</summary>
public sealed class DeviceCommand
{
    [JsonPropertyName("type")] public string Type { get; set; } = "vendor";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("payload")] public byte[]? Payload { get; set; }
    [JsonPropertyName("index")] public int? Index { get; set; }
    [JsonPropertyName("offset")] public int? Offset { get; set; }
    [JsonPropertyName("total")] public int? Total { get; set; }
    [JsonPropertyName("code")] public byte[]? Code { get; set; }
}

public sealed class MouseAction
{
    public MouseAction(string id, string label, string code)
    {
        Id = id;
        Label = label;
        Code = code;
    }

    public string Id { get; }
    public string Label { get; }
    public string Code { get; }
}

/// <summary>一次按键事件（来自旧版 KeyboardEvent 或 WPF 键盘事件的等价数据）。</summary>
public sealed class KeyboardEventData
{
    public string Code { get; init; } = "";
    public string Key { get; init; } = "";
    public int KeyCode { get; init; }
    public int? Location { get; init; }
    public bool CtrlKey { get; init; }
    public bool ShiftKey { get; init; }
    public bool AltKey { get; init; }
    public bool MetaKey { get; init; }
}

public sealed record RecordedKey(string Label, int WindowsKeyCode);

public sealed record KeyBindingResult(string Code, string Title);

/// <summary>插件内部可预期的业务错误（直接向用户展示消息）。</summary>
public sealed class MouseJzm7Exception : Exception
{
    public MouseJzm7Exception(string message) : base(message)
    {
    }

    public MouseJzm7Exception(string message, Exception inner) : base(message, inner)
    {
    }
}

internal static class ErrorText
{
    public static string Of(Exception? error) => error?.Message ?? "";
}

/// <summary>JSON 序列化/反序列化共用设置；属性名由特性固定，输出与旧版 Electron 插件保持一致。</summary>
public static class Jzm7Json
{
    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize<T>(T value, bool indented = false)
        => JsonSerializer.Serialize(value, indented ? Indented : Compact);

    public static JsonElement ToElement<T>(T value) => JsonSerializer.SerializeToElement(value, Compact);

    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    internal static string Slice(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}

/// <summary>模拟 JS 对 unknown 值的宽松取值/真值判断，保证对损坏 JSON 的容错与旧实现一致。</summary>
internal static class JsValue
{
    public static JsonElement? Get(JsonElement? obj, string name)
    {
        if (obj is { ValueKind: JsonValueKind.Object } element && element.TryGetProperty(name, out var value))
        {
            return value;
        }

        return null;
    }

    public static string? AsString(JsonElement? value)
        => value is { ValueKind: JsonValueKind.String } element ? element.GetString() : null;

    /// <summary>等价于 JS 的 Number(value)：无法转换为数字时返回 false（对应 NaN）。</summary>
    public static bool TryNumber(JsonElement? value, out double number)
    {
        number = double.NaN;
        if (value is not { } element)
        {
            return false;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                return element.TryGetDouble(out number);
            case JsonValueKind.Null:
                number = 0;
                return true;
            case JsonValueKind.True:
                number = 1;
                return true;
            case JsonValueKind.False:
                number = 0;
                return true;
            case JsonValueKind.String:
                var text = (element.GetString() ?? "").Trim();
                if (text.Length == 0)
                {
                    number = 0;
                    return true;
                }

                return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
            default:
                return false;
        }
    }

    /// <summary>等价于 JS 的 !!value。</summary>
    public static bool IsTruthy(JsonElement? value)
    {
        if (value is not { } element)
        {
            return false;
        }

        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => false,
            JsonValueKind.Number => element.TryGetDouble(out var number) && number != 0 && !double.IsNaN(number),
            JsonValueKind.String => (element.GetString() ?? "").Length > 0,
            _ => true,
        };
    }

    public static IReadOnlyList<JsonElement> ArrayItems(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Array } array)
        {
            return Array.Empty<JsonElement>();
        }

        var items = new List<JsonElement>(array.GetArrayLength());
        foreach (var item in array.EnumerateArray())
        {
            items.Add(item);
        }

        return items;
    }

    /// <summary>等价于 JS 的 String(value)，用于旧配置里的数字/字符串 ID 比较。</summary>
    public static string ToJsString(JsonElement? value)
    {
        if (value is not { } element)
        {
            return "undefined";
        }

        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? "",
            JsonValueKind.Number => element.TryGetDouble(out var number) && Math.Abs(number - Math.Truncate(number)) < 1e-9 && Math.Abs(number) < 1e15
                ? ((long)number).ToString(CultureInfo.InvariantCulture)
                : element.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => "null",
            JsonValueKind.Array => string.Join(",", ArrayItems(element).Select(item => item.ValueKind == JsonValueKind.Null ? "" : ToJsString(item))),
            JsonValueKind.Object => "[object Object]",
            _ => "undefined",
        };
    }
}
