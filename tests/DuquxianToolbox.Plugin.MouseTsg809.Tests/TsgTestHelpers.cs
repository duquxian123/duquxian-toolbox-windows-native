using System.IO;
using System.Text.Json.Nodes;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>测试共用的协议响应构造与配置/绑定辅助（对应原 vitest 各文件里的本地 helper）。</summary>
internal static class TsgTestHelpers
{
    public static MouseProfile CloneDefaultProfile() => TsgProtocol.CreateDefaultState().Profile.Clone();

    public static int[] ConfigResponse(Tsg809Config config)
    {
        var bytes = new int[64];
        bytes[0] = 0xaa;
        bytes[1] = 0x0e;
        bytes[9] = config.LightMode;
        bytes[10] = config.ReportRateIndex + 1;
        bytes[11] = 6;
        bytes[12] = config.DpiIndex + 1;
        for (var index = 0; index < config.DpiLevels.Count; index++)
        {
            var value = config.DpiLevels[index];
            bytes[13 + index * 2] = value & 0xff;
            bytes[14 + index * 2] = (value >> 8) & 0xff;
        }

        bytes[48] = config.ScrollReverse ? 1 : 0;
        bytes[49] = config.LodValue;
        bytes[50] = config.SensorFlags;
        bytes[51] = config.KeyRespond;
        bytes[52] = config.SleepMinutes;
        bytes[53] = config.GameMode ? 1 : 0;
        bytes[54] = ((config.WakeupMode & 0x0f) << 4) | (config.MoveLight ? 1 : 0);
        return bytes;
    }

    public static int[] BindingsResponse(IReadOnlyList<KeyBinding> bindings)
    {
        var bytes = new int[64];
        bytes[0] = 0xaa;
        bytes[1] = 0x08;
        for (var index = 0; index < bindings.Count; index++)
        {
            var offset = 8 + index * 4;
            bytes[offset] = bindings[index].Type;
            bytes[offset + 1] = bindings[index].Code1;
            bytes[offset + 2] = bindings[index].Code2;
            bytes[offset + 3] = bindings[index].Code3;
        }

        return bytes;
    }

    public static MouseMacro Macro(string id, string title, params MacroStep[] steps)
        => new() { Id = id, Title = title, Steps = [.. steps] };

    public static KeyBinding Binding(
        int index,
        string actionId,
        int type,
        int code1,
        int code2,
        int code3,
        string label,
        string? macroId = null)
        => new()
        {
            Index = index,
            ActionId = actionId,
            Type = type,
            Code1 = code1,
            Code2 = code2,
            Code3 = code3,
            Label = label,
            MacroId = macroId,
        };

    public static KeyBinding KeyboardABinding(int index)
        => Binding(index, "key.a", 16, 0, 4, 0, "A");

    public static MacroStep KeyboardStep(string id, int usage, bool down, int delayMs = 0, string label = "A")
        => new()
        {
            Id = id,
            Kind = MacroStepKind.Keyboard,
            Code = usage,
            Down = down,
            DelayMs = delayMs,
            Label = label,
        };

    public static MacroStep MouseStep(string id, int code, bool down, int delayMs = 0, string label = "鼠标")
        => new()
        {
            Id = id,
            Kind = MacroStepKind.Mouse,
            Code = code,
            Down = down,
            DelayMs = delayMs,
            Label = label,
        };

    public static MacroStep DelayStep(string id, int delayMs)
        => new()
        {
            Id = id,
            Kind = MacroStepKind.Delay,
            Code = 0,
            Down = false,
            DelayMs = delayMs,
            Label = $"延时 {delayMs} ms",
        };

    /// <summary>按原 vitest apply-executor 测试构造的最小有效配置（DPI 全部为同一值）。</summary>
    public static MouseProfile Profile(string name, int dpi) => new()
    {
        Id = "main",
        Name = name,
        Config = new Tsg809Config
        {
            DpiIndex = 0,
            DpiLevels = [dpi, dpi, dpi, dpi, dpi, dpi],
            ReportRateIndex = 1,
            LightMode = 0,
            ScrollReverse = false,
            LodValue = 0,
            SensorFlags = 0,
            KeyRespond = 0,
            SleepMinutes = 5,
            GameMode = false,
            WakeupMode = 0,
            MoveLight = false,
        },
        Bindings = [],
        Macros = [],
    };

    public static MouseProfile WithMacros(MouseProfile target, params string[] titles)
    {
        var copy = target.Clone();
        copy.Macros = titles
            .Select((title, index) => new MouseMacro
            {
                Id = $"macro-{index + 1}",
                Title = title,
                Steps =
                [
                    new MacroStep
                    {
                        Id = $"step-{index + 1}",
                        Kind = MacroStepKind.Keyboard,
                        Code = 4,
                        Down = true,
                        DelayMs = 0,
                        Label = "A",
                    },
                ],
            })
            .ToList();
        return copy;
    }

    public static string Json(MouseProfile profile) => TsgJson.Serialize(profile);

    public static string Json(Tsg809Config config) => TsgJson.Serialize(config);

    public static JsonObject Node<T>(T value)
        => TsgJson.ToNode(value) as JsonObject ?? new JsonObject();

    public static void DeleteTempDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // 清理临时目录失败不影响测试结果。
        }
    }
}
