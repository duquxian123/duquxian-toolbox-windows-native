using System.IO;
using DuquxianToolbox.Core.Hid;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>
/// 纯内存的假 TSG809 厂商通道：实现枚举/打开/读写；按命令字节回放固件版本、电量、配置、按键应答，
/// 保存写入的配置与按键字节，并模拟“槽位 9 读回恒为零”“配置/按键写入后读回不一致”“空白配置帧”等场景。
/// </summary>
internal sealed class FakeTsg809Device : ITsg809DeviceBackend
{
    public const string DefaultPath = @"\\?\hid#vid_a8a5&pid_2255&mi_02";
    public const string DefaultSerial = "TSG-SERIAL";

    private readonly object _gate = new();
    private readonly Queue<byte[]> _responses = new();
    private readonly List<HidDeviceInfo> _devices = [];
    private readonly int[] _configFrameBytes;
    private readonly int[] _bindingFrameBytes;
    private int _openCount;
    private int _disposeCount;
    private int _commandWriteCount;

    public FakeTsg809Device(string product = "USB Receiver", string serialNumber = DefaultSerial, string path = DefaultPath)
    {
        _devices.Add(new HidDeviceInfo(path, 0xa8a5, 0x2255, 0xff01, 0x10, product, "YJX", serialNumber));
        var profile = TsgProtocol.CreateDefaultState().Profile;
        _configFrameBytes = TsgTestHelpers.ConfigResponse(profile.Config);
        _bindingFrameBytes = new int[64];
        _bindingFrameBytes[0] = 0xaa;
        _bindingFrameBytes[1] = 0x08;
        for (var index = 0; index < 8; index++)
        {
            var offset = 8 + index * 4;
            _bindingFrameBytes[offset] = profile.Bindings[index].Type;
            _bindingFrameBytes[offset + 1] = profile.Bindings[index].Code1;
            _bindingFrameBytes[offset + 2] = profile.Bindings[index].Code2;
            _bindingFrameBytes[offset + 3] = profile.Bindings[index].Code3;
        }
    }

    public bool FailOpen { get; set; }

    public bool BreakConfigWriteBackOnce { get; set; }

    public bool BreakConfigWriteBackAlways { get; set; }

    public bool BreakBindingsWriteBackOnce { get; set; }

    public bool ReturnBlankConfigFrames { get; set; }

    public int BatteryLevel { get; set; } = 87;

    public bool Charging { get; set; } = true;

    public string Firmware { get; set; } = "1.5.0";

    public int OpenCount
    {
        get
        {
            lock (_gate)
            {
                return _openCount;
            }
        }
    }

    public int DisposeCount
    {
        get
        {
            lock (_gate)
            {
                return _disposeCount;
            }
        }
    }

    public int CommandWriteCount
    {
        get
        {
            lock (_gate)
            {
                return _commandWriteCount;
            }
        }
    }

    public int ConfigWriteCount { get; private set; }

    public int BindingsWriteCount { get; private set; }

    public int MacroDataWriteCount { get; private set; }

    public int MacroCommitCount { get; private set; }

    public Tsg809Config DeviceConfig
    {
        get
        {
            lock (_gate)
            {
                return TsgProtocol.ParseConfigResponse(_configFrameBytes, TsgProtocol.CreateDefaultState().Profile.Config)
                       ?? TsgProtocol.CreateDefaultState().Profile.Config;
            }
        }
    }

    public List<KeyBinding> DeviceBindings
    {
        get
        {
            lock (_gate)
            {
                return TsgProtocol.ParseBindingsResponse(_bindingFrameBytes, TsgProtocol.CreateDefaultState().Profile.Bindings) ?? [];
            }
        }
    }

    public void AddUnrelatedDevice()
    {
        lock (_gate)
        {
            _devices.Add(new HidDeviceInfo(@"\\?\hid#vid_1234&pid_0001", 0x1234, 0x0001, 0x0001, 0x02, "Keyboard", "Test", "KB1"));
        }
    }

    public void ClearDevices()
    {
        lock (_gate)
        {
            _devices.Clear();
        }
    }

    public void SetStoredBinding(int index, int type, int code1, int code2, int code3)
    {
        lock (_gate)
        {
            var offset = 8 + index * 4;
            _bindingFrameBytes[offset] = type & 0xff;
            _bindingFrameBytes[offset + 1] = code1 & 0xff;
            _bindingFrameBytes[offset + 2] = code2 & 0xff;
            _bindingFrameBytes[offset + 3] = code3 & 0xff;
        }
    }

    public IReadOnlyList<HidDeviceInfo> Enumerate()
    {
        lock (_gate)
        {
            return _devices.ToList();
        }
    }

    public ITsg809HidHandle Open(string path)
    {
        lock (_gate)
        {
            _openCount += 1;
        }

        if (FailOpen)
        {
            throw new IOException("拒绝访问");
        }

        return new Handle(this);
    }

    private void HandleWrite(byte[] report)
    {
        if (report.Length < 2)
        {
            return;
        }

        lock (_gate)
        {
            _commandWriteCount += 1;
            var reportId = report[0];
            var payload = report[1..];
            if (reportId == 6 && payload[0] == 0x0c)
            {
                // 读宏存储块：返回 Report ID 6 + 8 字节头 + 请求长度的零数据。
                var length = payload[1];
                var frame = new byte[1 + 8 + length];
                frame[0] = 0x06;
                frame[2] = 0x0c;
                frame[3] = (byte)length;
                _responses.Enqueue(frame);
                return;
            }

            if (payload[0] != 0x55)
            {
                return;
            }

            switch (payload[1])
            {
                case 0x03:
                    Enqueue(VersionFrame());
                    break;
                case 0x30:
                    Enqueue(BatteryFrame());
                    break;
                case 0x0e:
                    EnqueueConfigRead();
                    break;
                case 0x08:
                    Enqueue(_bindingFrameBytes.ToArray());
                    break;
                case 0x21:
                    Enqueue(Ack(0x21));
                    break;
                case 0x0f:
                    ConfigWriteCount += 1;
                    WriteConfigPayload(payload);
                    Enqueue(Ack(0x0f));
                    break;
                case 0x09:
                    BindingsWriteCount += 1;
                    WriteBindingsPayload(payload);
                    Enqueue(Ack(0x09));
                    break;
                case 0x0d:
                    MacroDataWriteCount += 1;
                    Enqueue(Ack(0x0d));
                    break;
                case 0x10:
                    MacroCommitCount += 1;
                    Enqueue(Ack(0x10));
                    break;
                default:
                    Enqueue(Ack(payload[1]));
                    break;
            }
        }
    }

    private void EnqueueConfigRead()
    {
        if (ReturnBlankConfigFrames)
        {
            var blank = new int[64];
            blank[0] = 0xaa;
            blank[1] = 0x0e;
            Enqueue(blank);
            return;
        }

        Enqueue(_configFrameBytes.ToArray());
    }

    private void WriteConfigPayload(byte[] payload)
    {
        for (var index = 9; index <= 54; index++)
        {
            _configFrameBytes[index] = payload[index];
        }

        if (BreakConfigWriteBackAlways || BreakConfigWriteBackOnce)
        {
            // 改掉灯光模式位，使配置读回与目标不一致。
            _configFrameBytes[9] ^= 0x01;
            if (BreakConfigWriteBackOnce)
            {
                BreakConfigWriteBackOnce = false;
            }
        }
    }

    private void WriteBindingsPayload(byte[] payload)
    {
        for (var index = 0; index < 8; index++)
        {
            var offset = 8 + index * 4;
            _bindingFrameBytes[offset] = payload[offset];
            _bindingFrameBytes[offset + 1] = payload[offset + 1];
            _bindingFrameBytes[offset + 2] = payload[offset + 2];
            _bindingFrameBytes[offset + 3] = payload[offset + 3];
        }

        // 槽位 9（索引 8）读回恒为零，与真实设备一致。
        var slot9 = 8 + 8 * 4;
        _bindingFrameBytes[slot9] = 0;
        _bindingFrameBytes[slot9 + 1] = 0;
        _bindingFrameBytes[slot9 + 2] = 0;
        _bindingFrameBytes[slot9 + 3] = 0;

        if (BreakBindingsWriteBackOnce)
        {
            BreakBindingsWriteBackOnce = false;
            // 把槽位 3（索引 2）的动作码改掉，使按键读回与目标不一致。
            _bindingFrameBytes[8 + 2 * 4 + 1] ^= 0x01;
        }
    }

    private int[] VersionFrame()
    {
        var frame = new int[64];
        frame[0] = 0xaa;
        frame[1] = 0x03;
        var parts = Firmware.Split('.');
        for (var index = 0; index < 3 && index < parts.Length; index++)
        {
            frame[23 + index] = 0x30 + (int.TryParse(parts[index], out var digit) ? digit : 0);
        }

        return frame;
    }

    private int[] BatteryFrame()
    {
        var frame = new int[64];
        frame[0] = 0xaa;
        frame[1] = 0x30;
        frame[8] = BatteryLevel;
        frame[9] = Charging ? 1 : 0;
        return frame;
    }

    private static int[] Ack(int command)
    {
        var frame = new int[64];
        frame[0] = 0xaa;
        frame[1] = command & 0xff;
        return frame;
    }

    private void Enqueue(int[] frame)
    {
        var bytes = new byte[frame.Length];
        for (var index = 0; index < frame.Length; index++)
        {
            bytes[index] = (byte)(frame[index] & 0xff);
        }

        _responses.Enqueue(bytes);
    }

    private sealed class Handle(FakeTsg809Device device) : ITsg809HidHandle
    {
        private bool _disposed;

        public byte[]? Read(int timeoutMs)
        {
            lock (device._gate)
            {
                return device._responses.Count > 0 ? device._responses.Dequeue() : null;
            }
        }

        public void Write(byte[] report, int timeoutMs) => device.HandleWrite(report);

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            lock (device._gate)
            {
                device._disposeCount += 1;
            }
        }
    }
}

/// <summary>测试用会话选项：缩短超时并用自增假时钟保证超时循环必然结束。</summary>
internal static class TsgTestOptions
{
    public static Tsg809SessionOptions Session()
    {
        long sessionClock = 0;
        long readbackClock = 0;
        return new Tsg809SessionOptions
        {
            ReadTimeoutMs = 200,
            WriteResponseTimeoutMs = 100,
            PollReadTimeoutMs = 1,
            WriteTimeoutMs = 100,
            MaxDrainFrames = 8,
            Now = () =>
            {
                sessionClock += 10;
                return sessionClock;
            },
            Readback = new ReadbackTiming
            {
                SettleMs = 0,
                PollMs = 1,
                TimeoutMs = 10,
                Now = () => readbackClock,
                Sleep = ms =>
                {
                    readbackClock += ms;
                    return Task.CompletedTask;
                },
            },
        };
    }
}
