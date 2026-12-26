using DuquxianToolbox.Core;

namespace DuquxianToolbox.Plugin.MouseJzm7;

public sealed record DeviceRefreshResult(
    MouseDeviceStatus Status,
    IReadOnlyList<MouseDeviceCandidate> Devices,
    string? Error);

/// <summary>
/// 界面与存储/HID 之间的门面（对应旧版 main/index.ts 的 IPC 处理器）：
/// 读取/保存配置、切换当前档案、导入旧配置、刷新设备状态、校验并写入设备。
/// </summary>
public sealed class MouseJzm7Service : IDisposable
{
    private readonly MouseJzm7Store _store;
    private readonly MouseJzm7Client _client;
    private readonly IToolLogger _log;

    private MouseJzm7Service(MouseJzm7Store store, MouseJzm7Client client, IToolLogger log)
    {
        _store = store;
        _client = client;
        _log = log;
    }

    public static async Task<MouseJzm7Service> CreateAsync(
        string dataDirectory,
        Func<Task<MouseState?>>? readLegacy = null,
        IToolLogger? log = null)
    {
        Action<string>? storeLog = log is { } logger ? message => logger.Info(message) : null;
        var store = await MouseJzm7Store.CreateAsync(dataDirectory, readLegacy, storeLog).ConfigureAwait(false);
        return new MouseJzm7Service(store, new MouseJzm7Client(), log ?? NullToolLogger.Instance);
    }

    public MouseState GetState() => _store.GetState();

    public async Task<MouseState> SaveProfileAsync(MouseProfile profile)
    {
        if (profile == null)
        {
            _log.Error("保存 JZM7 配置失败：预设数据无效");
            throw new MouseJzm7Exception("预设数据无效");
        }

        var data = new { profileId = profile.Id, profileName = profile.Name };
        try
        {
            var state = await _store.SaveProfileAsync(profile, profile.Id).ConfigureAwait(false);
            _log.Info("保存 JZM7 配置", data);
            return state;
        }
        catch (Exception error)
        {
            _log.Error("保存 JZM7 配置失败", error, data);
            throw;
        }
    }

    public async Task<MouseState> SetActiveProfileAsync(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            _log.Error("切换 JZM7 当前预设失败：预设编号无效", data: new { id });
            throw new MouseJzm7Exception("预设编号无效");
        }

        try
        {
            var state = await _store.SetActiveProfileAsync(id).ConfigureAwait(false);
            _log.Info("切换 JZM7 当前预设", new { id });
            return state;
        }
        catch (Exception error)
        {
            _log.Error("切换 JZM7 当前预设失败", error, new { id });
            throw;
        }
    }

    public async Task<(bool Imported, MouseState State)> ImportLegacyAsync()
    {
        try
        {
            var result = await _store.ImportLegacyAsync().ConfigureAwait(false);
            _log.Info("导入旧版 JZM7 配置", new
            {
                imported = result.Imported,
                profileCount = result.State.Profiles.Count,
                activeProfileId = result.State.ActiveProfileId,
            });
            return result;
        }
        catch (Exception error)
        {
            _log.Error("导入旧版 JZM7 配置失败", error);
            throw;
        }
    }

    /// <summary>枚举接收器并读取第一个（或指定）设备的状态；失败时返回未连接状态与错误说明。</summary>
    public async Task<DeviceRefreshResult> RefreshDeviceAsync(string? deviceId = null)
    {
        IReadOnlyList<MouseDeviceCandidate> devices;
        try
        {
            devices = await _client.EnumerateAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _log.Warn("枚举 JZM7 设备失败", new { deviceId }, error);
            return new DeviceRefreshResult(DeviceStatus.CreateDisconnected(), Array.Empty<MouseDeviceCandidate>(), error.Message);
        }

        if (devices.Count == 0)
        {
            _log.Info("未检测到 JZM7 接收器", new { deviceId });
            return new DeviceRefreshResult(DeviceStatus.CreateDisconnected(), devices, null);
        }

        var target = deviceId != null
            ? devices.FirstOrDefault(device => device.Id == deviceId) ?? devices[0]
            : devices[0];
        try
        {
            var status = await _client.StatusAsync(target.Id).ConfigureAwait(false);
            var statusData = new
            {
                product = status.Product,
                battery = status.Battery,
                firmware = status.Firmware,
                workMode = status.WorkMode,
                dpiIndex = status.DpiIndex,
                connected = status.Connected,
                deviceCount = devices.Count,
            };
            if (status.Connected)
            {
                _log.Info("读取 JZM7 设备状态", statusData);
            }
            else
            {
                _log.Warn("JZM7 设备未连接", statusData);
            }

            return new DeviceRefreshResult(status, devices, null);
        }
        catch (Exception error)
        {
            _log.Warn("读取 JZM7 设备状态失败", new { deviceId = target.Id, product = target.Product }, error);
            return new DeviceRefreshResult(DeviceStatus.CreateDisconnected(), devices, error.Message);
        }
    }

    /// <summary>清洗档案 → 校验 → 写入设备（失败自动回滚）→ 提交本地已保存状态。</summary>
    public async Task<ApplyResult> ApplyProfileAsync(MouseProfile requested)
    {
        if (requested == null)
        {
            _log.Error("写入 JZM7 配置失败：预设数据无效");
            throw new MouseJzm7Exception("预设数据无效");
        }

        string profileId = requested.Id;
        string profileName = requested.Name;
        MouseProfile profile;
        try
        {
            profile = _store.PrepareProfile(requested, requested.Id);
        }
        catch (Exception error)
        {
            _log.Error("写入 JZM7 配置失败：无法准备配置", error, new { profileId, profileName });
            throw;
        }

        profileId = profile.Id;
        profileName = profile.Name;

        var validationErrors = Jzm7Protocol.ValidateProfileForApply(profile);
        if (validationErrors.Count > 0)
        {
            _log.Error("JZM7 配置校验未通过，已取消写入", data: new { profileId, profileName, errors = validationErrors });
            throw new MouseJzm7Exception(string.Join("\n", validationErrors));
        }

        _log.Info("开始写入 JZM7 配置", new
        {
            profileId,
            profileName,
            macroCount = profile.Macros.Count,
            sensitivityCount = profile.Sensitivities.Count,
        });

        var rollbackProfile = _store.GetProfile(requested.Id);
        ApplyResult result;
        try
        {
            result = await _client.ApplyAsync(profile, rollbackProfile).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _log.Error("写入 JZM7 配置失败", error, new { profileId, profileName });
            throw;
        }

        try
        {
            await _store.CommitAppliedProfileAsync(profile, profile.Id).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _log.Error("JZM7 已写入设备，但本地配置保存失败", error, new { profileId, profileName });
            throw new MouseJzm7Exception("鼠标已写入，但本地配置保存失败。请修复磁盘权限后重新应用。", error);
        }

        _log.Info("JZM7 配置已写入并校验通过", new
        {
            profileId,
            profileName,
            message = result.Message,
            commandCount = result.CommandCount,
        });
        return result;
    }

    public void Stop() => _client.Stop();

    public void Dispose() => _client.Stop();
}
