using System.Text;
using DuquxianToolbox.Core.Hid;

namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>
/// JZM7 厂商 HID 会话（移植自 main/hid-session.ts，用 Core 的 <see cref="HidDevice"/> 替代 node-hid + worker 进程）。
/// 每个设备 ID 缓存一个已打开的句柄；所有阻塞读写都由调用方放在后台线程执行，这里用一把锁保证串行访问。
/// </summary>
public sealed class Jzm7HidSession : IApplyDriver
{
    public const int Jzm7VendorId = 0x369b;
    public const int Jzm7ProductId = 0x04f4;
    public const int Jzm7UsagePage = 0xffa0;
    public const int Jzm7Usage = 2;

    public const int AckTimeoutMs = 2500;
    public const int CommandGapMs = 200;
    public const int RetryGapMs = 120;
    public const int StatusTimeoutMs = 4000;
    public const int ReadSliceMs = 100;
    public const int MaxDrainFrames = 64;
    public const int WriteTimeoutMs = 2000;
    public const int MaxAttempts = 2;
    public const byte StatusQueryCommand = 0x50;

    private sealed class OpenDevice
    {
        public required string Id { get; init; }
        public required string Path { get; init; }
        public required HidDevice Handle { get; init; }
    }

    private readonly object _sync = new();
    private readonly Dictionary<string, OpenDevice> _sessions = new(StringComparer.Ordinal);

    // ------------------------------------------------------------------ 纯函数（可单测）

    /// <summary>设备 ID：优先使用去空白后的序列号，否则使用设备接口路径。</summary>
    public static string DeviceId(string path, string? serialNumber)
        => !string.IsNullOrWhiteSpace(serialNumber) ? serialNumber.Trim() : path;

    public static bool MatchesJzm7Hardware(HidDeviceInfo device)
        => device.VendorId == Jzm7VendorId
            && device.ProductId == Jzm7ProductId
            && device.UsagePage == Jzm7UsagePage
            && device.Usage == Jzm7Usage;

    public static IReadOnlyList<MouseDeviceCandidate> CandidatesFrom(IEnumerable<HidDeviceInfo> devices)
        => devices
            .Where(device => MatchesJzm7Hardware(device) && !string.IsNullOrEmpty(device.Path))
            .Select(device => new MouseDeviceCandidate
            {
                Id = DeviceId(device.Path, device.SerialNumber),
                Product = string.IsNullOrEmpty(device.Product) ? "JZ M7 Receiver" : device.Product!,
                Manufacturer = string.IsNullOrEmpty(device.Manufacturer) ? "ITON Corp." : device.Manufacturer!,
                SerialNumber = string.IsNullOrEmpty(device.SerialNumber) ? null : device.SerialNumber,
                VendorId = Jzm7VendorId,
                ProductId = Jzm7ProductId,
            })
            .ToList();

    /// <summary>解析 0x50 状态查询的响应帧：固件版本、电量、工作模式、当前 DPI 档位。</summary>
    public static MouseDeviceStatus ParseStatus(MouseDeviceCandidate candidate, byte[] frame, long? readAt = null)
    {
        var data = frame.Length > 0 && frame[0] == Jzm7Wire.InputReportId ? frame[1..] : frame;
        string? firmware = null;
        if (data.Length >= 18)
        {
            bool anyNonZero = false;
            for (int index = 14; index < 18; index++)
            {
                if (data[index] != 0)
                {
                    anyNonZero = true;
                    break;
                }
            }

            if (anyNonZero)
            {
                firmware = string.Join(".", data[14], data[15], data[16], data[17]);
            }
        }

        return new MouseDeviceStatus
        {
            Connected = true,
            Id = candidate.Id,
            Product = candidate.Product,
            Manufacturer = candidate.Manufacturer,
            SerialNumber = candidate.SerialNumber,
            Battery = data.Length > 7 && data[7] > 0 && data[7] <= 100 ? data[7] : null,
            WorkMode = data.Length > 1 ? data[1] : null,
            DpiIndex = data.Length > 10 && data[10] > 0 ? data[10] - 1 : null,
            Firmware = firmware,
            Raw = (byte[])frame.Clone(),
            ReadAt = readAt ?? Jzm7Json.NowMs(),
        };
    }

    // ------------------------------------------------------------------ 对外操作（同步；由客户端在 Task.Run 中调用）

    public IReadOnlyList<MouseDeviceCandidate> Enumerate() => CandidatesFrom(HidDevice.Enumerate());

    public MouseDeviceStatus ReadStatus(string? id = null)
    {
        lock (_sync)
        {
            try
            {
                return ReadStatusAttempt(id);
            }
            catch
            {
                return ReadStatusAttempt(id);
            }
        }
    }

    public ApplyResult ApplyProfile(string id, MouseProfile profile, MouseProfile? rollbackProfile = null)
    {
        lock (_sync)
        {
            return ApplyExecutor.ApplyProfileWithRollbackAsync(this, id, profile, rollbackProfile).GetAwaiter().GetResult();
        }
    }

    public ApplyResult RestoreProfile(string id, MouseProfile profile)
    {
        lock (_sync)
        {
            return ApplyExecutor.ApplyProfileOnceAsync(this, id, profile).GetAwaiter().GetResult();
        }
    }

    public void CloseAll()
    {
        lock (_sync)
        {
            foreach (var device in _sessions.Values)
            {
                DisposeQuietly(device.Handle);
            }

            _sessions.Clear();
        }
    }

    // ------------------------------------------------------------------ IApplyDriver

    Task<IApplyDevice> IApplyDriver.OpenAsync(string id)
    {
        try
        {
            var device = Open(id);
            return Task.FromResult<IApplyDevice>(new ApplyDeviceHandle(this, device));
        }
        catch (Exception ex)
        {
            return Task.FromException<IApplyDevice>(ex);
        }
    }

    private sealed class ApplyDeviceHandle : IApplyDevice
    {
        private readonly Jzm7HidSession _session;
        private readonly OpenDevice _device;

        public ApplyDeviceHandle(Jzm7HidSession session, OpenDevice device)
        {
            _session = session;
            _device = device;
        }

        public Task DrainAsync()
        {
            try
            {
                _session.Drain(_device);
                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        }

        public Task ExecuteAsync(DeviceCommand command, Action markWriteAttempted)
        {
            try
            {
                _session.Execute(_device, command, markWriteAttempted);
                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        }

        public Task CloseAsync()
        {
            _session.Invalidate(_device);
            return Task.CompletedTask;
        }
    }

    // ------------------------------------------------------------------ 会话内部实现

    private OpenDevice Open(string? id)
    {
        var available = Enumerate();
        var target = id != null ? available.FirstOrDefault(device => device.Id == id) : available.FirstOrDefault();
        if (target == null)
        {
            throw new MouseJzm7Exception("未找到 JZM7 接收器，请确认鼠标和接收器已连接");
        }

        var raw = HidDevice.Enumerate().FirstOrDefault(device =>
            MatchesJzm7Hardware(device) && DeviceId(device.Path, device.SerialNumber) == target.Id);
        if (raw == null)
        {
            throw new MouseJzm7Exception("JZM7 厂商 HID 通道不可用");
        }

        _sessions.TryGetValue(target.Id, out var existing);
        if (existing != null && existing.Path == raw.Path)
        {
            return existing;
        }

        if (existing != null)
        {
            _sessions.Remove(target.Id);
            DisposeQuietly(existing.Handle);
        }

        try
        {
            var handle = HidDevice.Open(raw.Path);
            var opened = new OpenDevice { Id = target.Id, Path = raw.Path, Handle = handle };
            _sessions[target.Id] = opened;
            return opened;
        }
        catch (Exception error)
        {
            throw new MouseJzm7Exception($"无法打开 JZM7 厂商通道。请先关闭原 JZM7 驱动后重试：{error.Message}", error);
        }
    }

    private void Drain(OpenDevice device)
    {
        for (int index = 0; index < MaxDrainFrames; index++)
        {
            var frame = device.Handle.Read(0);
            if (frame is null || frame.Length == 0)
            {
                return;
            }
        }
    }

    private void Invalidate(OpenDevice device)
    {
        if (_sessions.TryGetValue(device.Id, out var current) && ReferenceEquals(current.Handle, device.Handle))
        {
            _sessions.Remove(device.Id);
        }

        DisposeQuietly(device.Handle);
    }

    private static byte[] ReadUntil(HidDevice handle, Func<byte[], bool> accept, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            var frame = handle.Read(ReadSliceMs);
            if (frame is null || frame.Length == 0)
            {
                continue;
            }

            if (accept(frame))
            {
                return frame;
            }
        }

        throw new MouseJzm7Exception("等待鼠标确认超时");
    }

    private void Execute(OpenDevice device, DeviceCommand command, Action? onBeforeWrite)
    {
        var frame = Jzm7Wire.EncodeCommandFramePadded(command);
        Exception? lastError = null;
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            try
            {
                onBeforeWrite?.Invoke();
                device.Handle.Write(frame, WriteTimeoutMs);
                ReadUntil(device.Handle, ack => Jzm7Wire.CommandAckMatches(command, ack), AckTimeoutMs);
                if (CommandGapMs > 0)
                {
                    Thread.Sleep(CommandGapMs);
                }

                return;
            }
            catch (Exception error)
            {
                lastError = error;
                if (RetryGapMs > 0)
                {
                    Thread.Sleep(RetryGapMs);
                }
            }
        }

        throw new MouseJzm7Exception($"{command.Label} 写入失败：{ErrorText.Of(lastError)}");
    }

    private MouseDeviceStatus ReadStatusAttempt(string? id)
    {
        var available = Enumerate();
        var candidate = id != null ? available.FirstOrDefault(device => device.Id == id) : available.FirstOrDefault();
        if (candidate == null)
        {
            return DeviceStatus.CreateDisconnected();
        }

        var device = Open(candidate.Id);
        try
        {
            Drain(device);
            device.Handle.Write(Jzm7Wire.BuildReport(StatusQueryCommand), WriteTimeoutMs);
            var frame = ReadUntil(
                device.Handle,
                bytes => bytes.Length > 1 && bytes[0] == Jzm7Wire.InputReportId && bytes[1] == StatusQueryCommand,
                StatusTimeoutMs);
            return ParseStatus(candidate, frame);
        }
        catch
        {
            Invalidate(device);
            throw;
        }
    }

    private static void DisposeQuietly(HidDevice handle)
    {
        try
        {
            handle.Dispose();
        }
        catch
        {
            // 关闭句柄失败无需上抛
        }
    }
}
