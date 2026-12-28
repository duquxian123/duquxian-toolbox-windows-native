using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;

namespace DuquxianToolbox.Plugin.MouseTsg809.Models;

public static class TsgConstants
{
    public const int MaxDpiLevels = 6;
    public const int KeySlotCount = 9;

    /// <summary>9 个物理按键的用户显示名，下标与 KeyBinding.Index 一一对应。</summary>
    public static readonly string[] ButtonNames =
    [
        "鼠标左键",
        "鼠标右键",
        "按压滚轮",
        "左侧键 1",
        "左侧键 2",
        "滚轮后按键",
        "滚轮向上",
        "滚轮向下",
        "滚轮后按键 2",
    ];

    public static string ButtonName(int index)
        => index >= 0 && index < ButtonNames.Length ? ButtonNames[index] : "按键";

    public static readonly string[] ReportRateLabels = ["125 Hz", "250 Hz", "500 Hz", "1000 Hz"];

    public static readonly string[] LightModeLabels =
    [
        "波浪",
        "霓虹",
        "跑马灯",
        "YOYO",
        "单向闪",
        "循环呼吸",
        "关闭",
    ];
}

public enum Tsg809Model
{
    Unknown,
    M3311,
    M3395,
}

public static class Tsg809ModelExtensions
{
    public static string ToModelString(this Tsg809Model model) => model switch
    {
        Tsg809Model.M3311 => "3311",
        Tsg809Model.M3395 => "3395",
        _ => "unknown",
    };

    public static string ToDisplayLabel(this Tsg809Model model) => model switch
    {
        Tsg809Model.M3311 => "TSG809 3311",
        Tsg809Model.M3395 => "TSG809 3395",
        _ => "型号未识别",
    };
}

public sealed class Tsg809Config
{
    public int DpiIndex { get; set; }
    public List<int> DpiLevels { get; set; } = [];
    public int ReportRateIndex { get; set; }
    public int LightMode { get; set; }
    public bool ScrollReverse { get; set; }
    public int LodValue { get; set; }
    public int SensorFlags { get; set; }
    public int KeyRespond { get; set; }
    public int SleepMinutes { get; set; }
    public bool GameMode { get; set; }
    public int WakeupMode { get; set; }
    public bool MoveLight { get; set; }
    public int? RawHighspeedFlags { get; set; }
    public int? RawWakeupFlags { get; set; }

    public Tsg809Config Clone() => new()
    {
        DpiIndex = DpiIndex,
        DpiLevels = [.. DpiLevels],
        ReportRateIndex = ReportRateIndex,
        LightMode = LightMode,
        ScrollReverse = ScrollReverse,
        LodValue = LodValue,
        SensorFlags = SensorFlags,
        KeyRespond = KeyRespond,
        SleepMinutes = SleepMinutes,
        GameMode = GameMode,
        WakeupMode = WakeupMode,
        MoveLight = MoveLight,
        RawHighspeedFlags = RawHighspeedFlags,
        RawWakeupFlags = RawWakeupFlags,
    };
}

public sealed class KeyBinding
{
    public int Index { get; set; }
    public string ActionId { get; set; } = "";
    public int Type { get; set; }
    public int Code1 { get; set; }
    public int Code2 { get; set; }
    public int Code3 { get; set; }
    public string Label { get; set; } = "";
    public string? MacroId { get; set; }

    public KeyBinding Clone() => new()
    {
        Index = Index,
        ActionId = ActionId,
        Type = Type,
        Code1 = Code1,
        Code2 = Code2,
        Code3 = Code3,
        Label = Label,
        MacroId = MacroId,
    };
}

public enum MacroStepKind
{
    Keyboard,
    Mouse,
    Delay,
}

public static class MacroStepKindExtensions
{
    public static string ToWireString(this MacroStepKind kind) => kind switch
    {
        MacroStepKind.Keyboard => "keyboard",
        MacroStepKind.Mouse => "mouse",
        MacroStepKind.Delay => "delay",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static MacroStepKind? FromWireString(string? value) => value switch
    {
        "keyboard" => MacroStepKind.Keyboard,
        "mouse" => MacroStepKind.Mouse,
        "delay" => MacroStepKind.Delay,
        _ => null,
    };
}

public sealed class MacroStepKindJsonConverter : JsonConverter<MacroStepKind>
{
    public override MacroStepKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var parsed = MacroStepKindExtensions.FromWireString(reader.GetString());
            if (parsed is not null)
            {
                return parsed.Value;
            }
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number))
        {
            return number switch
            {
                0 => MacroStepKind.Keyboard,
                1 => MacroStepKind.Mouse,
                2 => MacroStepKind.Delay,
                _ => MacroStepKind.Keyboard,
            };
        }

        reader.Skip();
        return MacroStepKind.Keyboard;
    }

    public override void Write(Utf8JsonWriter writer, MacroStepKind value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToWireString());
}

public sealed class MacroStep
{
    public string Id { get; set; } = "";
    [JsonConverter(typeof(MacroStepKindJsonConverter))]
    public MacroStepKind Kind { get; set; }
    public int Code { get; set; }
    public bool Down { get; set; }
    public int DelayMs { get; set; }
    public string Label { get; set; } = "";

    public MacroStep Clone() => new()
    {
        Id = Id,
        Kind = Kind,
        Code = Code,
        Down = Down,
        DelayMs = DelayMs,
        Label = Label,
    };
}

public sealed class MouseMacro
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public List<MacroStep> Steps { get; set; } = [];

    public MouseMacro Clone() => new()
    {
        Id = Id,
        Title = Title,
        Steps = Steps.Select(step => step.Clone()).ToList(),
    };
}

public sealed class MouseProfile
{
    public string Id { get; set; } = "main";
    public string Name { get; set; } = "";
    public Tsg809Config Config { get; set; } = new();
    public List<KeyBinding> Bindings { get; set; } = [];
    public List<MouseMacro> Macros { get; set; } = [];

    public MouseProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        Config = Config.Clone(),
        Bindings = Bindings.Select(binding => binding.Clone()).ToList(),
        Macros = Macros.Select(macro => macro.Clone()).ToList(),
    };
}

/// <summary>按键预设：名称 + 8 个可配置按键（Index 1..8，不含锁定的鼠标左键）的映射快照。</summary>
public sealed class MousePreset
{
    public string Name { get; set; } = "";
    public List<KeyBinding> Bindings { get; set; } = []; // 仅 Index 1..8（不含锁定的鼠标左键）

    public MousePreset Clone() => new()
    {
        Name = Name,
        Bindings = Bindings.Select(binding => binding.Clone()).ToList(),
    };
}

public sealed class MouseState
{
    public int Version { get; set; } = 1;
    public MouseProfile Profile { get; set; } = new();

    public MouseState Clone() => new()
    {
        Version = Version,
        Profile = Profile.Clone(),
    };
}

public sealed record KeyAction(string Id, string Label, string Group, int Type, int Code1, int Code2, int Code3);

public sealed record EncodedCommand(int ReportId, byte[] Payload, string Label);

public sealed class MouseDeviceCandidate
{
    public string Id { get; init; } = "";
    public string Product { get; init; } = "";
    public string Manufacturer { get; init; } = "";
    public string? SerialNumber { get; init; }
    public ushort VendorId { get; init; }
    public ushort ProductId { get; init; }
    public Tsg809Model Model { get; init; }

    public string DisplayName
    {
        get
        {
            var model = Model == Tsg809Model.Unknown ? "型号未知" : $"TSG809 {Model.ToModelString()}";
            var tail = SerialNumber ?? (Id.Length > 24 ? "…" + Id[^20..] : Id);
            return $"{Product} · {model} · {tail}";
        }
    }
}

public sealed class MouseDeviceStatus
{
    public bool Connected { get; init; }
    public string? Id { get; init; }
    public string Product { get; init; } = "";
    public string Manufacturer { get; init; } = "";
    public string? SerialNumber { get; init; }
    public Tsg809Model Model { get; init; } = Tsg809Model.Unknown;
    public int? Battery { get; init; }
    public bool? Charging { get; init; }
    public string? Firmware { get; init; }
    public List<int> RawConfig { get; init; } = [];
    public List<int> RawBindings { get; init; } = [];
    public List<int> RawMacros { get; init; } = [];
    public long ReadAt { get; init; }
}

public sealed record ApplyResult(string Message, int CommandCount, bool Verified);

public sealed record BatteryInfo(int Battery, bool Charging);

/// <summary>插件内部的错误：与 Electron 原版的 RpcError 对应，Code 用于区分回滚状态（apply-rolled-back / apply-partial 等）。</summary>
public class Tsg809Exception : Exception
{
    public string? Code { get; }

    public Tsg809Exception(string message, string? code = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
    }
}

public static class TsgJson
{
    /// <summary>与 TypeScript 端 JSON.stringify / JSON.parse 对齐的序列化选项：camelCase、忽略 null 字段。</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    public static JsonNode? ToNode<T>(T value) => JsonSerializer.SerializeToNode(value, Options);

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(JsonNode? node) => node is null ? default : node.Deserialize<T>(Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);

    public static string ErrorMessage(Exception? error)
    {
        if (error is null)
        {
            return "";
        }

        return error switch
        {
            JsonException => error.Message,
            _ => error.Message,
        };
    }
}
