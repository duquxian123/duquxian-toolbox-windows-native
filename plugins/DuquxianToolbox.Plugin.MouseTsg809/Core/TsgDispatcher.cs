using System.Text.Json;
using System.Text.Json.Nodes;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

/// <summary>会话操作集合（对应原版 worker 进程里的 Tsg809WorkerOperations）。</summary>
public interface ITsg809SessionOperations
{
    Task<List<MouseDeviceCandidate>> EnumerateAsync();
    Task<MouseDeviceStatus> ReadStatusAsync(string? id);
    Task<MouseProfile> ReadDeviceProfileAsync(string? id, IReadOnlyList<MouseMacro>? fallbackMacros, IReadOnlyList<KeyBinding>? fallbackBindings);
    Task<ApplyResult> ApplyProfileAsync(string id, MouseProfile profile, MouseProfile baseline);
    Task<ApplyResult> RestoreProfileAsync(string id, MouseProfile baseline);
    Task CloseAsync();
}

/// <summary>一条 TSG809 请求（对应原版 Tsg809WorkerRequest 的 JSON 形态，字段以 JsonNode 承载以便校验非法输入）。</summary>
public sealed class Tsg809Command
{
    private JsonNode? _fallbackMacros;
    private JsonNode? _fallbackBindings;
    private bool _hasFallbackMacros;
    private bool _hasFallbackBindings;

    public string Cmd { get; init; } = "";
    public JsonNode? Id { get; init; }

    public JsonNode? FallbackMacros
    {
        get => _fallbackMacros;
        init
        {
            _fallbackMacros = value;
            _hasFallbackMacros = true;
        }
    }

    public JsonNode? FallbackBindings
    {
        get => _fallbackBindings;
        init
        {
            _fallbackBindings = value;
            _hasFallbackBindings = true;
        }
    }

    public JsonNode? Profile { get; init; }
    public JsonNode? Baseline { get; init; }

    /// <summary>是否显式提供了 fallbackMacros；显式 JSON null 与原版一样视为非法本地数据，而不是“未提供”。</summary>
    public bool HasFallbackMacros => _hasFallbackMacros;

    /// <summary>是否显式提供了 fallbackBindings；显式 JSON null 与原版一样视为非法本地数据，而不是“未提供”。</summary>
    public bool HasFallbackBindings => _hasFallbackBindings;
}

public sealed record CloseResult(bool Closed);

public delegate Task<object> Tsg809CommandHandler(Tsg809Command request);

/// <summary>
/// 原版 main/worker-handler.ts 的请求分发逻辑。原版跨进程的 worker-protocol 已去掉，
/// 这里保留同样的请求校验与错误文案，作为进程内的命令入口（便于测试与界面调用）。
/// </summary>
public static class Tsg809Dispatcher
{
    public static readonly IReadOnlyList<string> Commands =
    [
        "enumerate",
        "status",
        "read-device-profile",
        "apply",
        "restore",
        "close",
    ];

    private static string RequireId(JsonNode? id)
    {
        if (id is null || id.GetValueKind() != JsonValueKind.String)
        {
            throw new Tsg809Exception("TSG809 设备编号无效");
        }

        var value = id.GetValue<string>();
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new Tsg809Exception("TSG809 设备编号无效");
        }

        return value;
    }

    private static MouseProfile RequireProfile(JsonNode? value, string label)
    {
        if (value is not JsonObject source)
        {
            throw new Tsg809Exception($"{label}无效");
        }

        if (!source.TryGetPropertyValue("id", out var idNode)
            || idNode is null
            || idNode.GetValueKind() != JsonValueKind.String
            || idNode.GetValue<string>() != "main"
            || !source.TryGetPropertyValue("name", out var nameNode)
            || nameNode is null
            || nameNode.GetValueKind() != JsonValueKind.String
            || !source.TryGetPropertyValue("config", out var configNode)
            || configNode is not JsonObject
            || !source.TryGetPropertyValue("bindings", out var bindingsNode)
            || bindingsNode is not JsonArray
            || !source.TryGetPropertyValue("macros", out var macrosNode)
            || macrosNode is not JsonArray)
        {
            throw new Tsg809Exception($"{label}无效");
        }

        MouseProfile? profile;
        try
        {
            profile = source.Deserialize<MouseProfile>(TsgJson.Options);
        }
        catch (Exception error)
        {
            throw new Tsg809Exception($"{label}无效", inner: error);
        }

        if (profile is null)
        {
            throw new Tsg809Exception($"{label}无效");
        }

        return NormalizeProfile(profile);
    }

    /// <summary>补齐 JSON 中缺失或为 null 的集合字段，避免后续清洗/编码时出现空引用。</summary>
    internal static MouseProfile NormalizeProfile(MouseProfile profile)
    {
        profile.Id = "main";
        profile.Name ??= "";
        profile.Config ??= new Tsg809Config();
        profile.Config.DpiLevels ??= [];
        profile.Bindings ??= [];
        profile.Macros ??= [];
        foreach (var binding in profile.Bindings)
        {
            binding.ActionId ??= "";
            binding.Label ??= "";
        }

        foreach (var macro in profile.Macros)
        {
            macro.Id ??= "";
            macro.Title ??= "";
            macro.Steps ??= [];
            foreach (var step in macro.Steps)
            {
                step.Id ??= "";
                step.Label ??= "";
            }
        }

        return profile;
    }

    private static List<MouseMacro>? OptionalMacros(JsonNode? value, bool provided)
    {
        if (!provided)
        {
            return null;
        }

        if (value is not JsonArray)
        {
            throw new Tsg809Exception("本地宏数据无效");
        }

        try
        {
            var macros = value.Deserialize<List<MouseMacro>>(TsgJson.Options) ?? [];
            foreach (var macro in macros)
            {
                NormalizeMacro(macro);
            }

            return macros;
        }
        catch (Exception error)
        {
            throw new Tsg809Exception("本地宏数据无效", inner: error);
        }
    }

    private static void NormalizeMacro(MouseMacro macro)
    {
        macro.Id ??= "";
        macro.Title ??= "";
        macro.Steps ??= [];
        foreach (var step in macro.Steps)
        {
            step.Id ??= "";
            step.Label ??= "";
        }
    }

    private static List<KeyBinding>? OptionalBindings(JsonNode? value, bool provided)
    {
        if (!provided)
        {
            return null;
        }

        if (value is not JsonArray)
        {
            throw new Tsg809Exception("本地按键数据无效");
        }

        try
        {
            var bindings = value.Deserialize<List<KeyBinding>>(TsgJson.Options) ?? [];
            foreach (var binding in bindings)
            {
                binding.ActionId ??= "";
                binding.Label ??= "";
            }

            return bindings;
        }
        catch (Exception error)
        {
            throw new Tsg809Exception("本地按键数据无效", inner: error);
        }
    }

    private static string? OptionalStatusId(JsonNode? id)
        => id is not null && id.GetValueKind() == JsonValueKind.String ? id.GetValue<string>() : null;

    public static Tsg809CommandHandler CreateHandler(ITsg809SessionOperations operations)
    {
        ArgumentNullException.ThrowIfNull(operations);

        return async request =>
        {
            switch (request.Cmd)
            {
                case "enumerate":
                {
                    return await operations.EnumerateAsync().ConfigureAwait(false);
                }

                case "status":
                {
                    return await operations.ReadStatusAsync(OptionalStatusId(request.Id)).ConfigureAwait(false);
                }

                case "read-device-profile":
                {
                    var macros = OptionalMacros(request.FallbackMacros, request.HasFallbackMacros);
                    var bindings = OptionalBindings(request.FallbackBindings, request.HasFallbackBindings);
                    return await operations.ReadDeviceProfileAsync(OptionalStatusId(request.Id), macros, bindings).ConfigureAwait(false);
                }

                case "apply":
                {
                    var id = RequireId(request.Id);
                    var profile = RequireProfile(request.Profile, "目标配置");
                    var baseline = RequireProfile(request.Baseline, "设备基线");
                    return await operations.ApplyProfileAsync(id, profile, baseline).ConfigureAwait(false);
                }

                case "restore":
                {
                    var id = RequireId(request.Id);
                    var profile = RequireProfile(request.Profile, "恢复配置");
                    return await operations.RestoreProfileAsync(id, profile).ConfigureAwait(false);
                }

                case "close":
                {
                    await operations.CloseAsync().ConfigureAwait(false);
                    return new CloseResult(true);
                }

                default:
                    throw new Tsg809Exception("未知的 TSG809 请求");
            }
        };
    }
}
