using System.IO;
using System.Text;
using System.Text.Json;

namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>
/// JZM7 配置持久化：在 rootDir\jzm7.json 中保存三套配置档案（移植自 main/store.ts）。
/// 事务先写临时文件再原子替换，写盘失败时内存状态保持不变；首次创建时尝试从旧版驱动导入。
/// </summary>
public sealed class MouseJzm7Store
{
    private readonly string _rootDir;
    private readonly string _filePath;
    private readonly Func<Task<MouseState?>> _readLegacy;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private MouseState _state;
    private int _tempSequence;

    private MouseJzm7Store(string rootDir, MouseState initial, Func<Task<MouseState?>> readLegacy, Action<string>? log)
    {
        _rootDir = rootDir;
        _filePath = Path.Combine(rootDir, "jzm7.json");
        _state = initial.Clone();
        _readLegacy = readLegacy;
        _log = log;
    }

    public string FilePath => _filePath;

    /// <summary>
    /// 创建/加载存储。<paramref name="readLegacy"/> 为 null 时读取旧版驱动目录
    /// （设置了环境变量 TOOLBOX_TEST_USER_DATA 时跳过，与旧实现一致）。
    /// </summary>
    public static async Task<MouseJzm7Store> CreateAsync(
        string rootDir,
        Func<Task<MouseState?>>? readLegacy = null,
        Action<string>? log = null)
    {
        var filePath = Path.Combine(rootDir, "jzm7.json");
        var (raw, hasRaw, rawText) = ReadJsonRecovering(filePath, log);
        var existing = hasRaw ? StateNormalizer.NormalizeState(raw) : null;

        if (hasRaw && StateNormalizer.ProfileCount(raw) > 3)
        {
            try
            {
                var backupPath = Path.Combine(rootDir, $"jzm7-migration-backup-{Jzm7Json.NowMs()}.json");
                await AtomicWriteTextAsync(backupPath, FormatRaw(raw)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log?.Invoke($"JZM7 超出三个预设的迁移备份失败：{ex.Message}");
            }
        }

        if (existing != null)
        {
            return new MouseJzm7Store(rootDir, existing, readLegacy ?? DefaultLegacyReader, log);
        }

        var reader = readLegacy ?? DefaultLegacyReader;
        MouseState? legacy = null;
        try
        {
            legacy = await reader().ConfigureAwait(false);
        }
        catch
        {
            legacy = null;
        }

        if (legacy != null && legacy.Profiles.Count > 3)
        {
            try
            {
                var backupPath = Path.Combine(rootDir, $"jzm7-migration-backup-{Jzm7Json.NowMs()}.json");
                await AtomicWriteTextAsync(backupPath, Jzm7Json.Serialize(legacy, indented: true) + "\n").ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log?.Invoke($"JZM7 旧驱动迁移备份失败：{ex.Message}");
            }
        }

        var initial = legacy != null
            ? StateNormalizer.NormalizeState(Jzm7Json.ToElement(legacy)) ?? Jzm7Protocol.CreateDefaultState()
            : Jzm7Protocol.CreateDefaultState();
        var store = new MouseJzm7Store(rootDir, initial, reader, log);
        await store.TransactCoreAsync(_ => initial).ConfigureAwait(false);
        return store;
    }

    private static async Task<MouseState?> DefaultLegacyReader()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TOOLBOX_TEST_USER_DATA")))
        {
            return null;
        }

        return await LegacyImport.ReadLegacyStateAsync().ConfigureAwait(false);
    }

    private static (JsonElement? Raw, bool HasRaw, string RawText) ReadJsonRecovering(string filePath, Action<string>? log)
    {
        if (!File.Exists(filePath) && !Directory.Exists(filePath))
        {
            return (null, false, "");
        }

        string text;
        try
        {
            text = File.ReadAllText(filePath);
        }
        catch (Exception ex)
        {
            Quarantine(filePath, log, ex);
            return (null, false, "");
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return (document.RootElement.Clone(), true, text);
        }
        catch (Exception ex)
        {
            Quarantine(filePath, log, ex);
            return (null, false, "");
        }
    }

    private static void Quarantine(string filePath, Action<string>? log, Exception error)
    {
        try
        {
            var backupPath = $"{filePath}.corrupt-{Jzm7Json.NowMs()}";
            File.Move(filePath, backupPath, overwrite: true);
            log?.Invoke($"JZM7 配置损坏，已隔离到 {backupPath}：{error.Message}");
        }
        catch (Exception quarantineError)
        {
            log?.Invoke($"JZM7 配置损坏且隔离失败：{quarantineError.Message}");
            throw;
        }
    }

    private static string FormatRaw(JsonElement? raw)
    {
        if (raw is not { } element)
        {
            return "";
        }

        return JsonSerializer.Serialize(element, Jzm7Json.Indented) + "\n";
    }

    private static async Task AtomicWriteTextAsync(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var text = content.EndsWith('\n') ? content : content + "\n";
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(false)).ConfigureAwait(false);
    }

    private async Task PersistAsync(MouseState state)
    {
        Directory.CreateDirectory(_rootDir);
        var json = Jzm7Json.Serialize(state, indented: true) + "\n";
        int sequence = Interlocked.Increment(ref _tempSequence);
        var tempPath = $"{_filePath}.{Environment.ProcessId}.{Jzm7Json.NowMs()}.{sequence}.tmp";
        await File.WriteAllTextAsync(tempPath, json, new UTF8Encoding(false)).ConfigureAwait(false);
        try
        {
            File.Move(tempPath, _filePath, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(tempPath);
            }
            catch
            {
                // 清理临时文件失败不覆盖原始写入错误
            }

            throw;
        }
    }

    private async Task<MouseState> TransactCoreAsync(Func<MouseState, MouseState?> update)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var draft = _state.Clone();
            var next = update(draft) ?? draft;
            await PersistAsync(next).ConfigureAwait(false);
            _state = next;
            return next.Clone();
        }
        finally
        {
            _gate.Release();
        }
    }

    public MouseState GetState() => _state.Clone();

    public MouseProfile? GetProfile(string id)
    {
        var profile = _state.FindProfile(id);
        return profile?.Clone();
    }

    public MouseProfile PrepareProfile(MouseProfile input, string id)
        => PrepareProfile(Jzm7Json.ToElement(input), id);

    public MouseProfile PrepareProfile(JsonElement input, string id)
    {
        var fallback = _state.FindProfile(id) ?? throw new MouseJzm7Exception("预设不存在");
        return Jzm7Protocol.SanitizeProfile(input, fallback);
    }

    public Task<MouseState> SaveProfileAsync(MouseProfile input, string id)
        => SaveProfileAsync(Jzm7Json.ToElement(input), id);

    public Task<MouseState> SaveProfileAsync(JsonElement input, string id)
        => TransactCoreAsync(next =>
        {
            int index = next.Profiles.FindIndex(profile => profile.Id == id);
            if (index < 0)
            {
                throw new MouseJzm7Exception("预设不存在");
            }

            next.Profiles[index] = Jzm7Protocol.SanitizeProfile(input, next.Profiles[index]);
            return next;
        });

    public Task<MouseState> SetActiveProfileAsync(string id)
        => TransactCoreAsync(next =>
        {
            if (!next.Profiles.Any(profile => profile.Id == id))
            {
                throw new MouseJzm7Exception("预设不存在");
            }

            next.ActiveProfileId = id;
            return next;
        });

    public Task<MouseState> CommitAppliedProfileAsync(MouseProfile profile, string id)
        => TransactCoreAsync(next =>
        {
            int index = next.Profiles.FindIndex(candidate => candidate.Id == id);
            if (index < 0)
            {
                throw new MouseJzm7Exception("预设不存在");
            }

            next.Profiles[index] = profile.Clone();
            next.ActiveProfileId = id;
            return next;
        });

    public async Task<(bool Imported, MouseState State)> ImportLegacyAsync()
    {
        MouseState? legacy;
        try
        {
            legacy = await _readLegacy().ConfigureAwait(false);
        }
        catch
        {
            legacy = null;
        }

        if (legacy == null)
        {
            return (false, GetState());
        }

        var state = StateNormalizer.NormalizeState(Jzm7Json.ToElement(legacy)) ?? Jzm7Protocol.CreateDefaultState();
        var saved = await TransactCoreAsync(_ => state).ConfigureAwait(false);
        return (true, saved);
    }

    public Task FlushAsync() => Task.CompletedTask;
}
