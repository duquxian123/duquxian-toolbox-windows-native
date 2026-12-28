using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

/// <summary>
/// TSG809 本地配置存储：单个 JSON 文档（tsg809.json），内容为 { version: 1, profile }；
/// 按键预设单独存在 tsg809-presets.json，内容为 { version: 1, presets: [...] }。
/// 移植自 main/store.ts 及 fs-utils / json-document-store 的相关行为：
/// 读取损坏文件时隔离备份；提交时先原子写盘（临时文件 + 替换），写盘成功后才更新内存状态。
/// </summary>
public sealed class MouseTsg809Store
{
    private static int _temporarySequence;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private MouseState _state;
    private List<MousePreset> _presets;
    private Exception? _accumulatedError;
    private readonly Action<string, Exception?>? _log;

    public string FilePath { get; }

    public string PresetsFilePath { get; }

    private MouseTsg809Store(string rootDir, MouseState initial, List<MousePreset> presets, Action<string, Exception?>? log)
    {
        FilePath = Path.Combine(rootDir, "tsg809.json");
        PresetsFilePath = Path.Combine(rootDir, "tsg809-presets.json");
        _state = initial.Clone();
        _presets = TsgPresets.Normalize(presets);
        _log = log;
    }

    public static async Task<MouseTsg809Store> CreateAsync(string rootDir, Action<string, Exception?>? onLog = null)
    {
        Directory.CreateDirectory(rootDir);
        var filePath = Path.Combine(rootDir, "tsg809.json");
        var raw = await ReadJsonRecoveringAsync(filePath, onLog).ConfigureAwait(false);
        var presets = await LoadPresetsAsync(rootDir, onLog).ConfigureAwait(false);
        var existing = NormalizeState(raw);
        if (existing is not null)
        {
            return new MouseTsg809Store(rootDir, existing, presets, onLog);
        }

        if (IsTruthy(raw))
        {
            try
            {
                await AtomicJsonWriteAsync(
                    Path.Combine(rootDir, $"tsg809-invalid-{NowMs()}.json"),
                    raw).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                onLog?.Invoke("TSG809 无效配置备份失败", error);
            }
        }

        var initial = TsgProtocol.CreateDefaultState();
        var store = new MouseTsg809Store(rootDir, initial, presets, onLog);
        await store.WriteStateAsync(store._state).ConfigureAwait(false);
        return store;
    }

    public MouseState GetState() => _state.Clone();

    public MouseProfile GetProfile() => _state.Profile.Clone();

    /// <summary>读取内存中的 3 个按键预设（返回克隆，外部修改不影响内存状态）。</summary>
    public List<MousePreset> GetPresets() => ClonePresets(_presets);

    /// <summary>保存 3 个按键预设：先归一化，原子写盘成功后才更新内存；与配置草稿互不影响。</summary>
    public async Task<List<MousePreset>> SavePresetsAsync(IReadOnlyList<MousePreset> presets)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var normalized = TsgPresets.Normalize(presets);
            var document = new JsonObject
            {
                ["version"] = 1,
                ["presets"] = JsonSerializer.SerializeToNode(normalized, TsgJson.Options),
            };
            await AtomicJsonWriteAsync(PresetsFilePath, document).ConfigureAwait(false);
            _presets = normalized;
            return ClonePresets(_presets);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static List<MousePreset> ClonePresets(IReadOnlyList<MousePreset> presets)
        => presets.Select(preset => preset.Clone()).ToList();

    /// <summary>把界面提交的部分字段与当前本地配置浅合并后清洗（不写盘）。</summary>
    public MouseProfile PrepareProfile(JsonNode? input)
    {
        var merged = MergeProfile(_state.Profile, input);
        return TsgProtocol.SanitizeProfile(merged);
    }

    /// <summary>部分保存：未提供的字段保留当前值，写盘成功后才更新内存。</summary>
    public async Task<MouseState> SaveProfileAsync(JsonNode? input)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var draft = _state.Clone();
            draft.Profile = TsgProtocol.SanitizeProfile(MergeProfile(draft.Profile, input));
            await WriteStateAsync(draft).ConfigureAwait(false);
            _state = draft;
            return _state.Clone();
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<MouseState> SaveProfileAsync(MouseProfile input)
        => SaveProfileAsync(TsgJson.ToNode(input));

    /// <summary>硬件写入并读回确认后，把该配置提交为本地基准。</summary>
    public async Task<MouseState> CommitAppliedProfileAsync(MouseProfile profile)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var draft = _state.Clone();
            draft.Profile = TsgProtocol.SanitizeProfile(profile);
            await WriteStateAsync(draft).ConfigureAwait(false);
            _state = draft;
            return _state.Clone();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>把当前状态重新落盘并等待写入完成；若此前有写入失败则抛出。</summary>
    public async Task FlushAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            try
            {
                await WriteStateAsync(_state).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                AccumulateError(error);
            }

            if (_accumulatedError is not null)
            {
                var error = _accumulatedError;
                _accumulatedError = null;
                throw error;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void AccumulateError(Exception error)
    {
        _accumulatedError ??= error;
        try
        {
            _log?.Invoke("TSG809 配置保存失败", error);
        }
        catch
        {
            // 与 JSON 写队列一致：错误回调本身的异常不再向外传播。
        }
    }

    private Task WriteStateAsync(MouseState state)
        => AtomicJsonWriteAsync(FilePath, TsgJson.ToNode(state));

    private static JsonObject MergeProfile(MouseProfile current, JsonNode? input)
    {
        var merged = TsgJson.ToNode(current) as JsonObject ?? new JsonObject();
        if (input is JsonObject overrides)
        {
            foreach (var (key, value) in overrides)
            {
                merged[key] = value?.DeepClone();
            }
        }

        merged["id"] = "main";
        return merged;
    }

    // ------------------------------------------------------------------ 状态归一化

    private static MouseState? NormalizeState(JsonNode? input)
    {
        if (input is not JsonObject source)
        {
            return null;
        }

        if (!source.TryGetPropertyValue("version", out var versionNode) || !IsNumberOne(versionNode))
        {
            return null;
        }

        if (!source.TryGetPropertyValue("profile", out var profileNode) || profileNode is not JsonObject profileObject)
        {
            return null;
        }

        var defaults = TsgProtocol.CreateDefaultState();
        var merged = TsgJson.ToNode(defaults.Profile) as JsonObject ?? new JsonObject();
        foreach (var (key, value) in profileObject)
        {
            merged[key] = value?.DeepClone();
        }

        merged["id"] = "main";
        return new MouseState
        {
            Version = 1,
            Profile = TsgProtocol.SanitizeProfile(merged),
        };
    }

    private static double NumberOf(JsonNode? node)
    {
        if (node is JsonValue value && value.GetValueKind() == JsonValueKind.Number)
        {
            if (value.TryGetValue<double>(out var asDouble))
            {
                return asDouble;
            }

            if (value.TryGetValue<long>(out var asLong))
            {
                return asLong;
            }

            if (value.TryGetValue<int>(out var asInt))
            {
                return asInt;
            }

            return double.TryParse(node.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : double.NaN;
        }

        return double.NaN;
    }

    private static bool IsNumberOne(JsonNode? node)
    {
        if (node is null || node.GetValueKind() != JsonValueKind.Number)
        {
            return false;
        }

        return NumberOf(node) == 1;
    }

    private static bool IsTruthy(JsonNode? node)
    {
        if (node is null)
        {
            return false;
        }

        switch (node.GetValueKind())
        {
            case JsonValueKind.Null:
            case JsonValueKind.False:
                return false;
            case JsonValueKind.True:
                return true;
            case JsonValueKind.Number:
                var number = NumberOf(node);
                return !double.IsNaN(number) && number != 0;
            case JsonValueKind.String:
                return (node.GetValue<string>() ?? "").Length > 0;
            default:
                return true;
        }
    }

    // ------------------------------------------------------------------ 文件读写（原子写、隔离备份）

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static async Task<JsonNode?> ReadJsonAsync(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var text = await File.ReadAllTextAsync(path, Encoding.UTF8).ConfigureAwait(false);
        return JsonNode.Parse(text);
    }

    private static async Task<string> QuarantineJsonFileAsync(string path)
    {
        var sequence = Interlocked.Increment(ref _temporarySequence);
        var backupPath = $"{path}.corrupt-{NowMs()}.{sequence}";
        File.Move(path, backupPath);
        await Task.CompletedTask.ConfigureAwait(false);
        return backupPath;
    }

    private static async Task<JsonNode?> ReadJsonRecoveringAsync(string path, Action<string, Exception?>? onLog)
    {
        try
        {
            return await ReadJsonAsync(path).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            try
            {
                var backupPath = await QuarantineJsonFileAsync(path).ConfigureAwait(false);
                onLog?.Invoke($"TSG809 配置损坏，已隔离：{backupPath}", error);
                return null;
            }
            catch (Exception quarantineError)
            {
                onLog?.Invoke($"TSG809 配置损坏且隔离失败：{path}", quarantineError);
                throw;
            }
        }
    }

    /// <summary>
    /// 读取按键预设文件：不存在时用默认 3 个预设（只在内存，不立刻写盘）；
    /// 文件损坏或格式不对时把坏文件隔离改名并记录日志，然后回退默认预设。
    /// </summary>
    private static async Task<List<MousePreset>> LoadPresetsAsync(string rootDir, Action<string, Exception?>? onLog)
    {
        var path = Path.Combine(rootDir, "tsg809-presets.json");
        if (!File.Exists(path))
        {
            return TsgPresets.CreateDefaults();
        }

        try
        {
            var text = await File.ReadAllTextAsync(path, Encoding.UTF8).ConfigureAwait(false);
            var raw = JsonNode.Parse(text);
            return TsgPresets.Normalize(ParsePresetsDocument(raw));
        }
        catch (Exception error)
        {
            try
            {
                var backupPath = await QuarantinePresetsFileAsync(path).ConfigureAwait(false);
                onLog?.Invoke($"TSG809 预设文件损坏，已隔离：{backupPath}", error);
            }
            catch (Exception quarantineError)
            {
                onLog?.Invoke($"TSG809 预设文件损坏且隔离失败：{path}", quarantineError);
            }

            return TsgPresets.CreateDefaults();
        }
    }

    private static List<MousePreset> ParsePresetsDocument(JsonNode? raw)
    {
        if (raw is not JsonObject document
            || !document.TryGetPropertyValue("version", out var versionNode)
            || !IsNumberOne(versionNode))
        {
            throw new InvalidDataException("TSG809 预设文件缺少有效的 version");
        }

        if (!document.TryGetPropertyValue("presets", out var presetsNode) || presetsNode is not JsonArray presetsArray)
        {
            throw new InvalidDataException("TSG809 预设文件缺少 presets 列表");
        }

        if (presetsArray.Any(item => item is not JsonObject))
        {
            throw new InvalidDataException("TSG809 预设文件包含无效的预设条目");
        }

        return presetsArray.Deserialize<List<MousePreset>>(TsgJson.Options)
               ?? throw new InvalidDataException("TSG809 预设文件无法解析");
    }

    private static async Task<string> QuarantinePresetsFileAsync(string path)
    {
        var directory = Path.GetDirectoryName(path) ?? "";
        var sequence = Interlocked.Increment(ref _temporarySequence);
        var backupPath = Path.Combine(directory, $"tsg809-presets-invalid-{NowMs()}-{sequence}.json");
        File.Move(path, backupPath);
        await Task.CompletedTask.ConfigureAwait(false);
        return backupPath;
    }

    private static readonly JsonSerializerOptions FileJsonOptions = new()
    {
        WriteIndented = true,
        NewLine = "\n",
    };

    private static async Task AtomicJsonWriteAsync(string path, JsonNode? value)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var sequence = Interlocked.Increment(ref _temporarySequence);
        var temporaryPath = $"{path}.{Environment.ProcessId}.{NowMs()}.{sequence}.tmp";
        var text = (value is null ? "null" : value.ToJsonString(FileJsonOptions)) + "\n";
        await File.WriteAllTextAsync(temporaryPath, text, new UTF8Encoding(false)).ConfigureAwait(false);
        try
        {
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch
            {
                // 忽略清理临时文件的失败。
            }

            throw;
        }
    }
}
