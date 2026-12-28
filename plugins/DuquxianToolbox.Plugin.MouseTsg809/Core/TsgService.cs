using System.Text.Json.Nodes;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

/// <summary>
/// 插件的应用服务：把本地存储（store）与 HID 会话组合起来，逻辑对应原版 main/index.ts 的 IPC 处理器
/// 以及 main/client.ts 中 apply 的编排（先枚举、读基线，再写入；仅当写入通过读回确认后才提交本地配置）。
/// </summary>
public sealed class Tsg809Service
{
    private readonly MouseTsg809Store _store;
    private readonly Tsg809HidSession _session;
    private readonly Action<string, Exception?>? _log;

    public Tsg809Service(MouseTsg809Store store, Tsg809HidSession session, Action<string, Exception?>? log = null)
    {
        _store = store;
        _session = session;
        _log = log;
    }

    public static async Task<Tsg809Service> CreateAsync(
        string dataDirectory,
        ITsg809DeviceBackend? backend = null,
        Tsg809SessionOptions? options = null,
        Action<string, Exception?>? log = null)
    {
        var store = await MouseTsg809Store.CreateAsync(
            dataDirectory,
            (message, error) => log?.Invoke($"{message}{(error is not null ? "：" + error.Message : "")}", error)).ConfigureAwait(false);
        var session = new Tsg809HidSession(backend, options);
        return new Tsg809Service(store, session, log);
    }

    public MouseState GetState() => _store.GetState();

    public MouseProfile GetProfile() => _store.GetProfile();

    public List<MousePreset> GetPresets() => _store.GetPresets();

    public Task<List<MousePreset>> SavePresetsAsync(IReadOnlyList<MousePreset> presets)
        => _store.SavePresetsAsync(presets);

    public Task<MouseState> SaveProfileAsync(MouseProfile profile)
        => _store.SaveProfileAsync(profile);

    public Task<MouseState> SaveProfileAsync(JsonNode? input)
        => _store.SaveProfileAsync(input);

    public Task<List<MouseDeviceCandidate>> EnumerateAsync()
        => _session.EnumerateAsync();

    private static MouseDeviceCandidate? SelectDevice(IReadOnlyList<MouseDeviceCandidate> devices, string? deviceId)
    {
        if (!string.IsNullOrEmpty(deviceId))
        {
            foreach (var device in devices)
            {
                if (device.Id == deviceId)
                {
                    return device;
                }
            }
        }

        return devices.Count > 0 ? devices[0] : null;
    }

    /// <summary>对应原版 refresh-device：未指定设备时取枚举到的第一个设备并读取状态；没有设备时返回未连接状态。</summary>
    public async Task<MouseDeviceStatus> RefreshDeviceAsync(string? deviceId = null)
    {
        if (!string.IsNullOrEmpty(deviceId))
        {
            return await _session.ReadStatusAsync(deviceId).ConfigureAwait(false);
        }

        var devices = await _session.EnumerateAsync().ConfigureAwait(false);
        if (devices.Count == 0)
        {
            return TsgHardware.CreateDisconnectedStatus(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        var status = await _session.ReadStatusAsync(devices[0].Id).ConfigureAwait(false);
        _log?.Invoke(
            $"TSG809 设备状态已刷新：connected={status.Connected}, model={status.Model.ToModelString()}, battery={status.Battery}, firmware={status.Firmware}",
            null);
        return status;
    }

    private async Task<string> FirstDeviceIdAsync()
    {
        var devices = await _session.EnumerateAsync().ConfigureAwait(false);
        if (devices.Count == 0)
        {
            throw new Tsg809Exception("未找到 TSG809 鼠标");
        }

        return devices[0].Id;
    }

    /// <summary>
    /// 对应原版 read-device-profile：读取设备 DPI/灯光/按键，宏与槽位 9 等不可靠读回字段使用本地最后已知数据对齐。
    /// </summary>
    public async Task<MouseProfile> ReadDeviceProfileAsync(string? deviceId = null)
    {
        var id = !string.IsNullOrEmpty(deviceId) ? deviceId : await FirstDeviceIdAsync().ConfigureAwait(false);
        var local = _store.GetProfile();
        return await _session.ReadDeviceProfileAsync(id, local.Macros, local.Bindings).ConfigureAwait(false);
    }

    /// <summary>
    /// 对应原版 apply-profile + client.apply：清洗目标配置 → 枚举设备 → 读取基线（带本地宏/按键回退）→ 带读回验证写入 → 提交本地配置。
    /// </summary>
    public async Task<ApplyResult> ApplyProfileAsync(MouseProfile input, string? deviceId = null)
    {
        var profile = _store.PrepareProfile(TsgJson.ToNode(input));
        var previous = _store.GetProfile();
        var previousMacros = previous.Macros;
        var previousBindings = previous.Bindings;
        try
        {
            var result = await TsgCommitPolicy.ApplyVerifiedThenCommitAsync(
                () => ApplyToDeviceAsync(profile, previousMacros, previousBindings, deviceId),
                () => _store.CommitAppliedProfileAsync(profile)).ConfigureAwait(false);
            _log?.Invoke(
                $"TSG809 配置已应用：profileId={profile.Id}, commandCount={result.CommandCount}, verified={result.Verified}",
                null);
            return result;
        }
        catch (LocalCommitError error)
        {
            _log?.Invoke($"TSG809 硬件已写入但本地配置保存失败：{error.Cause?.Message}", error.Cause);
            throw new Tsg809Exception(
                "鼠标已写入并读回确认，但本地配置保存失败。请修复磁盘权限后重新保存。",
                inner: error);
        }
        catch (Exception error)
        {
            _log?.Invoke($"TSG809 配置应用失败：{error.Message}", error);
            throw;
        }
    }

    private async Task<ApplyResult> ApplyToDeviceAsync(
        MouseProfile profile,
        IReadOnlyList<MouseMacro> fallbackMacros,
        IReadOnlyList<KeyBinding> fallbackBindings,
        string? deviceId)
    {
        var devices = await _session.EnumerateAsync().ConfigureAwait(false);
        var device = SelectDevice(devices, deviceId);
        if (device is null)
        {
            throw new Tsg809Exception("未找到 TSG809 鼠标");
        }

        if (device.Model == Tsg809Model.Unknown)
        {
            throw new Tsg809Exception("TSG809 型号未知，仅允许读取，已拒绝写入");
        }

        var baseline = await _session.ReadDeviceProfileAsync(device.Id, fallbackMacros, fallbackBindings).ConfigureAwait(false);
        return await _session.ApplyProfileAsync(device.Id, profile, baseline).ConfigureAwait(false);
    }

    /// <summary>
    /// 把设备配置与按键恢复为已读取的设备基线（宏按本地保存数据重新发送）。
    /// 对应原版 client.ts 中的 restore 命令；原界面只在写入过程中工作进程中断时自动调用，这里开放为可手动触发的恢复操作。
    /// </summary>
    public async Task<ApplyResult> RestoreBaselineAsync(MouseProfile baseline, string? deviceId = null)
    {
        var devices = await _session.EnumerateAsync().ConfigureAwait(false);
        var device = SelectDevice(devices, deviceId);
        if (device is null)
        {
            throw new Tsg809Exception("未找到 TSG809 鼠标");
        }

        if (device.Model == Tsg809Model.Unknown)
        {
            throw new Tsg809Exception("TSG809 型号未知，仅允许读取，已拒绝写入");
        }

        var result = await _session.RestoreProfileAsync(device.Id, baseline).ConfigureAwait(false);
        _log?.Invoke($"TSG809 设备基线已恢复：commandCount={result.CommandCount}, verified={result.Verified}", null);
        return result;
    }

    /// <summary>只关闭所有活动 HID 句柄，不把本地配置写回磁盘（供后台只读采样退出时使用，避免旧内存状态覆盖最新配置）。</summary>
    public Task CloseSessionAsync() => _session.CloseAllAsync();

    /// <summary>关闭所有活动 HID 句柄并落盘本地配置（对应原版 stop）。</summary>
    public async Task CloseAsync()
    {
        await CloseSessionAsync().ConfigureAwait(false);
        await _store.FlushAsync().ConfigureAwait(false);
    }
}
