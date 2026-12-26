using System.Buffers.Binary;
using System.IO;
using System.Text;
using DuquxianToolbox.Core;

namespace DuquxianToolbox.Plugin.Organizer.Tests;

/// <summary>每个测试独立的临时工作目录。</summary>
public sealed class TestWorkspace : IDisposable
{
    public TestWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "organizer-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string Dir(string name)
    {
        string path = Path.Combine(Root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    public string MakeFile(string path, string content, DateTime? mtime = null) =>
        MakeFile(path, Encoding.UTF8.GetBytes(content), mtime);

    public string MakeFile(string path, byte[] content, DateTime? mtime = null)
    {
        string? parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllBytes(path, content);
        if (mtime is { } local)
        {
            File.SetLastWriteTime(path, local);
        }

        return path;
    }

    public void Dispose()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }

                return;
            }
            catch (IOException)
            {
                Thread.Sleep(100);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }
}

/// <summary>内存版 IToolContext：设置直接存在字典里，用于模拟插件重启后沿用设置。</summary>
public sealed class TestToolContext : IToolContext
{
    private readonly Dictionary<string, string> _settings = new(StringComparer.Ordinal);

    public TestToolContext(string dataDirectory)
    {
        DataDirectory = dataDirectory;
        Directory.CreateDirectory(dataDirectory);
    }

    public string DataDirectory { get; }

    public List<(string Message, NotificationLevel Level)> Notifications { get; } = new();

    public IToolLogger Log { get; } = NullToolLogger.Instance;

    public string GetSetting(string key, string defaultValue = "") =>
        _settings.TryGetValue(key, out string? value) ? value : defaultValue;

    public void SetSetting(string key, string value) => _settings[key] = value;

    public void CopyText(string text)
    {
    }

    public void Notify(string message, NotificationLevel level = NotificationLevel.Info) =>
        Notifications.Add((message, level));
}

/// <summary>在代码里构造微型 JPEG / TIFF / PNG / WebP / MP4 样本（移植自 Electron 版测试）。</summary>
public static class MediaFixtures
{
    public const ulong Unix2023_03_15 = 1678857600; // 2023-03-15T08:00:00Z
    public const ulong MvhdEpochOffset = 2082844800;

    public static byte[] Box(string type, byte[] payload)
    {
        var result = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(0, 4), (uint)(8 + payload.Length));
        Encoding.ASCII.GetBytes(type).CopyTo(result, 4);
        payload.CopyTo(result, 8);
        return result;
    }

    public static byte[] Concat(params byte[][] parts)
    {
        int total = parts.Sum(part => part.Length);
        var result = new byte[total];
        int offset = 0;
        foreach (byte[] part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }

        return result;
    }

    public static byte[] MvhdPayload(int version, ulong seconds)
    {
        var payload = new byte[version == 0 ? 100 : 112];
        payload[0] = (byte)version;
        if (version == 0)
        {
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4, 4), (uint)seconds);
        }
        else
        {
            BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(4, 8), seconds);
        }

        return payload;
    }

    public static byte[] MvhdBox(int version, ulong seconds) => Box("mvhd", MvhdPayload(version, seconds));

    private static readonly byte[] FtypPayload = { 0x69, 0x73, 0x6f, 0x6d, 0, 0, 0, 1, 0x69, 0x73, 0x6f, 0x6d };

    public static byte[] SampleMp4(ulong seconds, int version = 0) =>
        Concat(Box("ftyp", FtypPayload), Box("moov", MvhdBox(version, seconds)));

    /// <summary>moov 在文件末尾（手机录像的典型布局），mdat 内容里掺入伪 box 头字节。</summary>
    public static byte[] SampleMp4MoovAtEnd(ulong seconds, int mdatSize = 4096)
    {
        var mdatPayload = new byte[mdatSize];
        // 伪造成 moov/mvhd 样式的字节，验证遍历器不会进入 mdat 数据区误判
        BinaryPrimitives.WriteUInt32BigEndian(mdatPayload.AsSpan(0, 4), 16);
        Encoding.ASCII.GetBytes("moov").CopyTo(mdatPayload, 4);
        BinaryPrimitives.WriteUInt32BigEndian(mdatPayload.AsSpan(8, 4), 16);
        Encoding.ASCII.GetBytes("mvhd").CopyTo(mdatPayload, 12);
        return Concat(
            Box("ftyp", FtypPayload),
            Box("mdat", mdatPayload),
            Box("moov", MvhdBox(0, seconds)));
    }

    /// <summary>构造只含一个 Exif 日期标签的最小 TIFF（IFD0 → ExifIFD 单条目）。tag 默认 DateTimeOriginal(0x9003)。</summary>
    public static byte[] SampleTiff(string dateTime, bool littleEndian = true, ushort tag = 0x9003)
    {
        byte[] text = Encoding.ASCII.GetBytes(dateTime + "\0");
        var tiff = new byte[44 + text.Length];
        void WriteU16(int offset, ushort value)
        {
            if (littleEndian)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(offset, 2), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(offset, 2), value);
            }
        }

        void WriteU32(int offset, uint value)
        {
            if (littleEndian)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(offset, 4), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(tiff.AsSpan(offset, 4), value);
            }
        }

        tiff[0] = littleEndian ? (byte)'I' : (byte)'M';
        tiff[1] = littleEndian ? (byte)'I' : (byte)'M';
        WriteU16(2, 42);
        WriteU32(4, 8); // IFD0 偏移
        WriteU16(8, 1); // IFD0 条目数
        WriteU16(10, 0x8769); // ExifIFD 指针
        WriteU16(12, 4);
        WriteU32(14, 1);
        WriteU32(18, 26); // ExifIFD 偏移
        WriteU32(22, 0);
        WriteU16(26, 1); // ExifIFD 条目数
        WriteU16(28, tag);
        WriteU16(30, 2); // ASCII
        WriteU32(32, (uint)text.Length);
        WriteU32(36, 44);
        WriteU32(40, 0);
        text.CopyTo(tiff, 44);
        return tiff;
    }

    /// <summary>构造带 Exif 日期的最小 EXIF JPEG（II 小端 TIFF，ExifIFD 单条目）。</summary>
    public static byte[] SampleExifJpeg(string dateTime, ushort tag = 0x9003)
    {
        byte[] tiff = SampleTiff(dateTime, littleEndian: true, tag: tag);
        byte[] app1Payload = Concat(Encoding.Latin1.GetBytes("Exif\0\0"), tiff);
        var header = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(0, 2), 0xFFE1);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2, 2), (ushort)(2 + app1Payload.Length));
        return Concat(new byte[] { 0xFF, 0xD8 }, header, app1Payload, new byte[] { 0xFF, 0xD9 });
    }

    public static byte[] SampleExifPng(string dateTime)
    {
        byte[] tiff = SampleTiff(dateTime, littleEndian: true);
        byte[] signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        byte[] eXIf = PngChunk("eXIf", tiff);
        byte[] iend = PngChunk("IEND", Array.Empty<byte>());
        return Concat(signature, eXIf, iend);
    }

    public static byte[] SampleExifWebp(string dateTime)
    {
        byte[] tiff = SampleTiff(dateTime, littleEndian: false);
        byte[] exifPayload = Concat(Encoding.ASCII.GetBytes("Exif\0\0"), tiff);
        byte[] chunk = Concat(Encoding.ASCII.GetBytes("EXIF"), BitConverter.GetBytes((uint)exifPayload.Length), exifPayload);
        if ((exifPayload.Length & 1) != 0)
        {
            chunk = Concat(chunk, new byte[] { 0 });
        }

        byte[] riffBody = Concat(Encoding.ASCII.GetBytes("WEBP"), chunk);
        return Concat(Encoding.ASCII.GetBytes("RIFF"), BitConverter.GetBytes((uint)riffBody.Length), riffBody);
    }

    private static byte[] PngChunk(string type, byte[] data)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        return Concat(length, Encoding.ASCII.GetBytes(type), data, new byte[] { 0, 0, 0, 0 });
    }

    /// <summary>与 Electron 测试一致的本地时间：2024-05-01 12:00:00。</summary>
    public static DateTime Midday2024May1 => new(2024, 5, 1, 12, 0, 0, DateTimeKind.Local);
}
