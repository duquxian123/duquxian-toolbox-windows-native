namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>JZM7 报告帧编码与确认帧匹配（移植自 shared/wire.ts）。</summary>
public static class Jzm7Wire
{
    public const byte OutputReportId = 0xa0;
    public const byte InputReportId = 0xa1;
    public const int ReportLength = 64;

    public static byte[] EncodeCommandFrame(DeviceCommand command)
    {
        var frame = new List<byte>(ReportLength) { OutputReportId };
        if (command.Type == "vendor")
        {
            frame.Add(0xdf);
            if (command.Payload != null)
            {
                frame.AddRange(command.Payload);
            }
        }
        else if (command.Type == "keymap")
        {
            // 设备协议里按键槽位后面直接跟键码，没有额外的长度字节。
            frame.Add(0x48);
            frame.Add((byte)(command.Index ?? 0));
            if (command.Code != null)
            {
                frame.AddRange(command.Code);
            }
        }
        else
        {
            int offset = command.Offset ?? 0;
            frame.Add(0x4a);
            frame.Add((byte)(command.Index ?? 0));
            frame.Add((byte)(offset & 0xff));
            frame.Add((byte)(command.Total ?? 0));
            if (command.Code != null)
            {
                frame.AddRange(command.Code);
            }
        }

        return frame.Take(ReportLength).ToArray();
    }

    public static bool CommandAckMatches(DeviceCommand command, byte[] frame)
    {
        if (frame.Length == 0 || frame[0] != InputReportId)
        {
            return false;
        }

        if (command.Type == "vendor")
        {
            if (frame.Length < 2 || frame[1] != 0xdf)
            {
                return false;
            }

            var expected = command.Payload ?? Array.Empty<byte>();
            int count = Math.Min(4, expected.Length);
            for (int index = 0; index < count; index++)
            {
                if (index + 2 >= frame.Length || frame[index + 2] != expected[index])
                {
                    return false;
                }
            }

            return true;
        }

        if (command.Type == "keymap")
        {
            if (frame.Length < 3 || frame[1] != 0x48 || frame[2] != (byte)(command.Index ?? 0))
            {
                return false;
            }

            var code = command.Code ?? Array.Empty<byte>();
            int count = Math.Min(3, code.Length);
            for (int index = 0; index < count; index++)
            {
                if (index + 3 >= frame.Length || frame[index + 3] != code[index])
                {
                    return false;
                }
            }

            return true;
        }

        return frame.Length >= 5
            && frame[1] == 0x4a
            && frame[2] == (byte)(command.Index ?? 0)
            && frame[3] == (byte)((command.Offset ?? 0) & 0xff)
            && frame[4] == (byte)(command.Total ?? 0);
    }

    public static byte[] EncodeCommandFramePadded(DeviceCommand command)
    {
        var padded = new byte[ReportLength];
        var encoded = EncodeCommandFrame(command);
        Buffer.BlockCopy(encoded, 0, padded, 0, Math.Min(encoded.Length, ReportLength));
        return padded;
    }

    /// <summary>构造 64 字节输出报告：[0xA0, 命令字节, 数据…]，数据超出部分截断、不足补 0。</summary>
    public static byte[] BuildReport(byte command, byte[]? data = null)
    {
        var bytes = new byte[ReportLength];
        bytes[0] = OutputReportId;
        bytes[1] = command;
        if (data != null)
        {
            int count = Math.Min(data.Length, ReportLength - 2);
            for (int index = 0; index < count; index++)
            {
                bytes[index + 2] = data[index];
            }
        }

        return bytes;
    }
}
