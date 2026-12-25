namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>
/// 面向界面层的设备客户端（移植自 main/client.ts）。旧版通过 utilityProcess 隔离阻塞 HID 调用，
/// 这里改为把每次会话操作放进 <see cref="Task.Run(Action)"/>，不占用界面线程。
/// </summary>
public sealed class MouseJzm7Client
{
    private readonly Jzm7HidSession _session = new();

    public Task<IReadOnlyList<MouseDeviceCandidate>> EnumerateAsync()
        => Task.Run(() => _session.Enumerate());

    public Task<MouseDeviceStatus> StatusAsync(string? id = null)
        => Task.Run(() => _session.ReadStatus(id));

    public async Task<ApplyResult> ApplyAsync(MouseProfile profile, MouseProfile? rollbackProfile = null)
    {
        var devices = await EnumerateAsync().ConfigureAwait(false);
        var device = devices.FirstOrDefault();
        if (device == null)
        {
            throw new MouseJzm7Exception("未找到 JZM7 接收器");
        }

        return await Task.Run(() => _session.ApplyProfile(device.Id, profile, rollbackProfile)).ConfigureAwait(false);
    }

    public Task<ApplyResult> RestoreAsync(string id, MouseProfile profile)
        => Task.Run(() => _session.RestoreProfile(id, profile));

    public void Stop() => _session.CloseAll();
}
