using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Core;

/// <summary>HID 响应帧归一化与命令报告编码（移植自 main/response.ts）。</summary>
public static class TsgResponse
{
    public const int ResponseHead = 0xaa;

    public static int[] NormalizeResponseFrame(IReadOnlyList<int> frame)
    {
        var bytes = new int[frame.Count];
        for (var index = 0; index < frame.Count; index++)
        {
            bytes[index] = frame[index] & 0xff;
        }

        if (bytes.Length > 0 && bytes[0] == ResponseHead)
        {
            return bytes;
        }

        if (bytes.Length > 1 && bytes[1] == ResponseHead)
        {
            return bytes[1..];
        }

        return bytes;
    }

    public static int[] NormalizeResponseFrame(IReadOnlyList<byte> frame)
    {
        var bytes = new int[frame.Count];
        for (var index = 0; index < frame.Count; index++)
        {
            bytes[index] = frame[index] & 0xff;
        }

        if (bytes.Length > 0 && bytes[0] == ResponseHead)
        {
            return bytes;
        }

        if (bytes.Length > 1 && bytes[1] == ResponseHead)
        {
            return bytes[1..];
        }

        return bytes;
    }

    public static bool IsCommandResponse(IReadOnlyList<int> frame, int commandByte)
    {
        var bytes = NormalizeResponseFrame(frame);
        return bytes.Length > 1
               && bytes[0] == ResponseHead
               && bytes[1] == (commandByte & 0xff);
    }

    public static bool IsCommandResponse(IReadOnlyList<byte> frame, int commandByte)
    {
        var bytes = NormalizeResponseFrame(frame);
        return bytes.Length > 1
               && bytes[0] == ResponseHead
               && bytes[1] == (commandByte & 0xff);
    }

    public static byte[] EncodeReportBytes(EncodedCommand command)
    {
        var report = new byte[1 + command.Payload.Length];
        report[0] = (byte)(command.ReportId & 0xff);
        for (var index = 0; index < command.Payload.Length; index++)
        {
            report[index + 1] = (byte)(command.Payload[index] & 0xff);
        }

        return report;
    }

    public static int[]? ExtractMacroChunk(IReadOnlyList<int> raw, int expectedLength)
    {
        var bytes = new List<int>(raw.Count);
        for (var index = 0; index < raw.Count; index++)
        {
            bytes.Add(raw[index] & 0xff);
        }

        if (bytes.Count > 0 && bytes[0] == 0x06)
        {
            bytes.RemoveAt(0);
        }

        if (bytes.Count < 8 + expectedLength)
        {
            return null;
        }

        return bytes.GetRange(8, expectedLength).ToArray();
    }

    public static byte[]? ExtractMacroChunk(IReadOnlyList<byte> raw, int expectedLength)
    {
        var bytes = new List<byte>(raw.Count);
        for (var index = 0; index < raw.Count; index++)
        {
            bytes.Add((byte)(raw[index] & 0xff));
        }

        if (bytes.Count > 0 && bytes[0] == 0x06)
        {
            bytes.RemoveAt(0);
        }

        if (bytes.Count < 8 + expectedLength)
        {
            return null;
        }

        return bytes.GetRange(8, expectedLength).ToArray();
    }
}
