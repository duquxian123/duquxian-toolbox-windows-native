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

    private MouseJzm7Service(MouseJzm7Store store, MouseJzm7Client client)
    {
        _store = store;
        _client = client;
    }

    public static async Task<MouseJzm7Service> CreateAsync(
        string dataDirectory,
        Func<Task<MouseState?>>? readLegacy = null)
    {
        var store = await MouseJzm7Store.CreateAsync(dataDirectory, readLegacy).ConfigureAwait(false);
        return new MouseJzm7Service(store, new MouseJzm7Client());
    }

    public MouseState GetState() => _store.GetState();

    public Task<MouseState> SaveProfileAsync(MouseProfile profile)
    {
        if (profile == null)
        {
            throw new MouseJzm7Exception("预设数据无效");
        }

        return _store.SaveProfileAsync(profile, profile.Id);
    }

    public Task<MouseState> SetActiveProfileAsync(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            throw new MouseJzm7Exception("预设编号无效");
        }

        return _store.SetActiveProfileAsync(id);
    }

    public Task<(bool Imported, MouseState State)> ImportLegacyAsync() => _store.ImportLegacyAsync();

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
            return new DeviceRefreshResult(DeviceStatus.CreateDisconnected(), Array.Empty<MouseDeviceCandidate>(), error.Message);
        }

        if (devices.Count == 0)
        {
            return new DeviceRefreshResult(DeviceStatus.CreateDisconnected(), devices, null);
        }

        var target = deviceId != null
            ? devices.FirstOrDefault(device => device.Id == deviceId) ?? devices[0]
            : devices[0];
        try
        {
            var status = await _client.StatusAsync(target.Id).ConfigureAwait(false);
            return new DeviceRefreshResult(status, devices, null);
        }
        catch (Exception error)
        {
            return new DeviceRefreshResult(DeviceStatus.CreateDisconnected(), devices, error.Message);
        }
    }

    /// <summary>清洗档案 → 校验 → 写入设备（失败自动回滚）→ 提交本地已保存状态。</summary>
    public async Task<ApplyResult> ApplyProfileAsync(MouseProfile requested)
    {
        if (requested == null)
        {
            throw new MouseJzm7Exception("预设数据无效");
        }

        var profile = _store.PrepareProfile(requested, requested.Id);
        var validationErrors = Jzm7Protocol.ValidateProfileForApply(profile);
        if (validationErrors.Count > 0)
        {
            throw new MouseJzm7Exception(string.Join("\n", validationErrors));
        }

        var rollbackProfile = _store.GetProfile(requested.Id);
        var result = await _client.ApplyAsync(profile, rollbackProfile).ConfigureAwait(false);
        try
        {
            await _store.CommitAppliedProfileAsync(profile, profile.Id).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            throw new MouseJzm7Exception("鼠标已写入，但本地配置保存失败。请修复磁盘权限后重新应用。", error);
        }

        return result;
    }

    public void Stop() => _client.Stop();

    public void Dispose() => _client.Stop();
}
