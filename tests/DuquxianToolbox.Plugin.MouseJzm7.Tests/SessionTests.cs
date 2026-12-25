using DuquxianToolbox.Core.Hid;

namespace DuquxianToolbox.Plugin.MouseJzm7.Tests;

/// <summary>确认帧匹配（shared/wire.ts 的隔离/匹配规则）。</summary>
public class WireAckTests
{
    [Fact]
    public void MatchesVendorAckByTypeAndFirstFourPayloadBytes()
    {
        var command = new DeviceCommand
        {
            Type = "vendor",
            Payload = new byte[] { 0x01, 0x03, 0x4c, 0x03, 0x01 },
        };

        Assert.True(Jzm7Wire.CommandAckMatches(command, new byte[] { 0xa1, 0xdf, 0x01, 0x03, 0x4c, 0x03 }));
        Assert.False(Jzm7Wire.CommandAckMatches(command, new byte[] { 0xa1, 0xdf, 0x01, 0x03, 0x4e, 0x03 }));
        Assert.False(Jzm7Wire.CommandAckMatches(command, new byte[] { 0xa0, 0xdf, 0x01, 0x03, 0x4c, 0x03 }));
        Assert.False(Jzm7Wire.CommandAckMatches(command, new byte[] { 0xa1, 0x50, 0x01, 0x03, 0x4c, 0x03 }));
        Assert.False(Jzm7Wire.CommandAckMatches(command, new byte[] { 0xa1, 0xdf }));
    }

    [Fact]
    public void MatchesKeymapAckBySlotAndFirstThreeCodeBytes()
    {
        var command = new DeviceCommand
        {
            Type = "keymap",
            Index = 5,
            Code = new byte[] { 0x10, 0x00, 0x77, 0x00, 0x00 },
        };

        Assert.True(Jzm7Wire.CommandAckMatches(command, new byte[] { 0xa1, 0x48, 0x05, 0x10, 0x00, 0x77 }));
        Assert.False(Jzm7Wire.CommandAckMatches(command, new byte[] { 0xa1, 0x48, 0x04, 0x10, 0x00, 0x77 }));
        Assert.False(Jzm7Wire.CommandAckMatches(command, new byte[] { 0xa1, 0x48, 0x05, 0x10, 0x00, 0x78 }));
        Assert.False(Jzm7Wire.CommandAckMatches(command, new byte[] { 0xa1, 0x4a, 0x05, 0x10, 0x00, 0x77 }));
    }

    [Fact]
    public void MatchesMacroAckByIndexOffsetAndTotal()
    {
        var command = new DeviceCommand
        {
            Type = "macro",
            Index = 0,
            Offset = 0,
            Total = 20,
            Code = new byte[] { 0x01, 0x40, 0x80, 0x32, 0x00 },
        };

        Assert.True(Jzm7Wire.CommandAckMatches(command, new byte[] { 0xa1, 0x4a, 0x00, 0x00, 0x14 }));
        Assert.False(Jzm7Wire.CommandAckMatches(command, new byte[] { 0xa1, 0x4a, 0x00, 0x00, 0x15 }));
        Assert.False(Jzm7Wire.CommandAckMatches(command, new byte[] { 0xa1, 0x4a, 0x00, 0x05, 0x14 }));
        Assert.False(Jzm7Wire.CommandAckMatches(command, new byte[] { 0xa1, 0x4a, 0x00, 0x00 }));
        Assert.False(Jzm7Wire.CommandAckMatches(command, new byte[] { 0xa1 }));
    }

    [Fact]
    public void PadsEncodedCommandFramesToSixtyFourBytes()
    {
        var padded = Jzm7Wire.EncodeCommandFramePadded(new DeviceCommand
        {
            Type = "keymap",
            Index = 5,
            Code = new byte[] { 0x10, 0x00, 0x77, 0x00, 0x00 },
        });

        Assert.Equal(Jzm7Wire.ReportLength, padded.Length);
        Assert.Equal(new byte[] { 0xa0, 0x48, 0x05, 0x10, 0x00, 0x77, 0x00, 0x00 }, padded.Take(8).ToArray());
        Assert.All(padded.Skip(8), value => Assert.Equal(0, value));
    }
}

/// <summary>HID 会话里的纯函数：硬件筛选、设备 ID、状态帧解析（对应 hid-session.ts 中的可单测部分）。</summary>
public class HidSessionPureTests
{
    private static HidDeviceInfo Info(
        string path = @"\\?\hid#vid_369b&pid_04f4#1",
        ushort vendorId = 0x369b,
        ushort productId = 0x04f4,
        ushort usagePage = 0xffa0,
        ushort usage = 2,
        string? product = "JZ M7 Receiver",
        string? manufacturer = "ITON Corp.",
        string? serialNumber = "SN-001")
        => new(path, vendorId, productId, usagePage, usage, product, manufacturer, serialNumber);

    [Fact]
    public void DeviceIdPrefersTrimmedSerialNumberAndFallsBackToPath()
    {
        Assert.Equal("SN1", Jzm7HidSession.DeviceId(@"\\?\hid#x", "  SN1  "));
        Assert.Equal(@"\\?\hid#x", Jzm7HidSession.DeviceId(@"\\?\hid#x", null));
        Assert.Equal(@"\\?\hid#x", Jzm7HidSession.DeviceId(@"\\?\hid#x", "   "));
    }

    [Fact]
    public void FiltersCandidatesByTheExactJzm7VendorInterface()
    {
        var devices = new[]
        {
            Info(serialNumber: "  SN-1  "),
            Info(path: @"\\?\hid#vid_369b&pid_04f4#2", usagePage: 0x0001, serialNumber: "keyboard-iface"),
            Info(path: @"\\?\hid#vid_369b&pid_04f4#3", usage: 1),
            Info(path: @"\\?\hid#vid_369b&pid_04f4#4", productId: 0x04f5),
            Info(path: @"\\?\hid#vid_046d&pid_04f4#5", vendorId: 0x046d),
            Info(path: "", serialNumber: "no-path"),
            Info(path: @"\\?\hid#vid_369b&pid_04f4#6", product: null, manufacturer: null, serialNumber: null),
        };

        var candidates = Jzm7HidSession.CandidatesFrom(devices);

        Assert.Equal(2, candidates.Count);

        Assert.Equal("SN-1", candidates[0].Id);
        Assert.Equal("JZ M7 Receiver", candidates[0].Product);
        Assert.Equal("ITON Corp.", candidates[0].Manufacturer);
        Assert.Equal("  SN-1  ", candidates[0].SerialNumber);
        Assert.Equal(Jzm7HidSession.Jzm7VendorId, candidates[0].VendorId);
        Assert.Equal(Jzm7HidSession.Jzm7ProductId, candidates[0].ProductId);

        Assert.Equal(@"\\?\hid#vid_369b&pid_04f4#6", candidates[1].Id);
        Assert.Equal("JZ M7 Receiver", candidates[1].Product);
        Assert.Equal("ITON Corp.", candidates[1].Manufacturer);
        Assert.Null(candidates[1].SerialNumber);
    }

    private static MouseDeviceCandidate Candidate() => new()
    {
        Id = "SN-1",
        Product = "JZ M7 Receiver",
        Manufacturer = "ITON Corp.",
        SerialNumber = "SN-1",
    };

    private static byte[] StatusFrame(byte? reportId, int length)
    {
        // data 是去掉可选 0xA1 报告 ID 前缀之后的负载
        byte[] data = new byte[length - (reportId is null ? 0 : 1)];
        data[1] = 2; // 工作模式
        data[7] = 85; // 电量
        data[10] = 3; // 当前 DPI 档（1 起）
        data[14] = 1;
        data[15] = 2;
        data[16] = 3;
        data[17] = 4;

        var frame = new byte[length];
        if (reportId is byte id)
        {
            frame[0] = id;
            Array.Copy(data, 0, frame, 1, data.Length);
        }
        else
        {
            Array.Copy(data, 0, frame, 0, data.Length);
        }

        return frame;
    }

    [Fact]
    public void ParsesStatusFrameWithInputReportIdPrefix()
    {
        var frame = StatusFrame(reportId: 0xa1, length: 64);
        var status = Jzm7HidSession.ParseStatus(Candidate(), frame, readAt: 1234);

        Assert.True(status.Connected);
        Assert.Equal("SN-1", status.Id);
        Assert.Equal("JZ M7 Receiver", status.Product);
        Assert.Equal("ITON Corp.", status.Manufacturer);
        Assert.Equal("SN-1", status.SerialNumber);
        Assert.Equal(2, status.WorkMode);
        Assert.Equal(85, status.Battery);
        Assert.Equal(2, status.DpiIndex);
        Assert.Equal("1.2.3.4", status.Firmware);
        Assert.Equal(1234, status.ReadAt);
        Assert.Equal(frame, status.Raw);
    }

    [Fact]
    public void ParsesStatusFrameWithoutInputReportIdPrefix()
    {
        var frame = StatusFrame(reportId: null, length: 64);
        var status = Jzm7HidSession.ParseStatus(Candidate(), frame);

        Assert.True(status.Connected);
        Assert.Equal(2, status.WorkMode);
        Assert.Equal(85, status.Battery);
        Assert.Equal(2, status.DpiIndex);
        Assert.Equal("1.2.3.4", status.Firmware);
        Assert.True(status.ReadAt > 0);
    }

    [Fact]
    public void TreatsZeroBatteryZeroDpiAndZeroFirmwareAsUnknown()
    {
        var frame = new byte[64];
        frame[0] = 0xa1;
        var status = Jzm7HidSession.ParseStatus(Candidate(), frame);

        Assert.True(status.Connected);
        Assert.Null(status.Battery);
        Assert.Null(status.DpiIndex);
        Assert.Null(status.Firmware);
        Assert.Equal(0, status.WorkMode);
    }

    [Fact]
    public void IgnoresOutOfRangeBatteryAndSurvivesTruncatedFrames()
    {
        var high = new byte[64];
        high[0] = 0xa1;
        high[1 + 7] = 150;
        var highStatus = Jzm7HidSession.ParseStatus(Candidate(), high);
        Assert.Null(highStatus.Battery);

        var shortFrame = new byte[] { 0xa1 };
        var shortStatus = Jzm7HidSession.ParseStatus(Candidate(), shortFrame);
        Assert.True(shortStatus.Connected);
        Assert.Null(shortStatus.Battery);
        Assert.Null(shortStatus.WorkMode);
        Assert.Null(shortStatus.DpiIndex);
        Assert.Null(shortStatus.Firmware);
    }

    [Fact]
    public void DisconnectedStatusHasNoDeviceIdentity()
    {
        var status = DeviceStatus.CreateDisconnected();

        Assert.False(status.Connected);
        Assert.Null(status.Id);
        Assert.Null(status.Battery);
        Assert.Null(status.DpiIndex);
        Assert.Null(status.Firmware);
        Assert.True(status.ReadAt > 0);
    }
}

/// <summary>模块元数据契约：Id / Title / 图标 / 顺序 / 视图类型。</summary>
public class ModuleTests
{
    [Fact]
    public void ExposesTheFinalToolboxIdentity()
    {
        var module = new MouseJzm7Module();

        Assert.Equal("mouse-jzm7", module.Id);
        Assert.Equal("JZM7鼠标驱动", module.Title);
        Assert.Equal("\uE962", module.Glyph);
        Assert.Equal(20, module.Order);
    }
}
