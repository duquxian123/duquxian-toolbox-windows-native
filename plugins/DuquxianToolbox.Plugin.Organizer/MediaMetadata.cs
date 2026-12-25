using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace DuquxianToolbox.Plugin.Organizer;

/// <summary>解析结果：用于分类的时间，以及它是否来自拍摄信息（而不是文件修改时间）。</summary>
public readonly record struct CaptureTimeResult(DateTimeOffset TakenAt, bool Captured);

/// <summary>
/// 媒体时间读取（对应 Electron 版 main/metadata.ts）。
/// 纯 C# 实现：JPEG / TIFF（以及 PNG eXIf、WebP EXIF）的 EXIF 日期解析，MP4/MOV/M4V 的 mvhd box 解析。
/// </summary>
public static class MediaMetadata
{
    private const long MvhdEpochOffsetSeconds = 2082844800L;
    private const int MaxExifReadBytes = 2 * 1024 * 1024;
    private const double MinRepresentableUnixMs = -62135596800000d; // 0001-01-01T00:00:00Z
    private const double MaxRepresentableUnixMs = 253402300799999d; // 9999-12-31T23:59:59.999Z

    private static readonly HashSet<string> Mp4Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4",
        ".mov",
        ".m4v",
    };

    private static readonly long MinValidUnixMs =
        new DateTimeOffset(new DateTime(1990, 1, 1, 0, 0, 0, DateTimeKind.Local)).ToUnixTimeMilliseconds();

    // 与 exifr 支持的 EXIF 日期写法一致：YYYY:MM:DD HH:MM:SS（允许 - 分隔与 T 分隔，允许带小数秒等后缀）。
    private static readonly Regex ExifDatePattern = new(
        @"^([0-9]{4})[:\-]([0-9]{2})[:\-]([0-9]{2})[ T]([0-9]{2}):([0-9]{2}):([0-9]{2})",
        RegexOptions.CultureInvariant);

    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    // ------------------------------------------------------------------ 合理性校验

    /// <summary>1990-01-01（本地时间）到当前时刻之间的时间视为可信的拍摄时间。</summary>
    public static bool IsSaneTime(double unixMs)
    {
        if (double.IsNaN(unixMs) || double.IsInfinity(unixMs))
        {
            return false;
        }

        double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return unixMs >= MinValidUnixMs && unixMs <= now;
    }

    public static bool IsSaneTime(DateTimeOffset time) => IsSaneTime((double)time.ToUnixTimeMilliseconds());

    // ------------------------------------------------------------------ MP4 / MOV mvhd

    /// <summary>解析 mvhd box payload 的 creation_time（1904 年起秒数，UTC）。</summary>
    public static DateTimeOffset? ParseMvhdPayload(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 8)
        {
            return null;
        }

        byte version = payload[0];
        double seconds;
        if (version == 0)
        {
            seconds = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4, 4));
        }
        else if (version == 1)
        {
            if (payload.Length < 12)
            {
                return null;
            }

            seconds = BinaryPrimitives.ReadUInt64BigEndian(payload.Slice(4, 8));
        }
        else
        {
            return null;
        }

        double unixMs = (seconds - MvhdEpochOffsetSeconds) * 1000d;
        if (!double.IsFinite(unixMs) || unixMs < MinRepresentableUnixMs || unixMs > MaxRepresentableUnixMs)
        {
            // JS 的 new Date(unixMs) 在这些情况下得到 Invalid Date，对应返回 null。
            return null;
        }

        long ms = (long)Math.Truncate(unixMs);
        return DateTimeOffset.FromUnixTimeMilliseconds(ms);
    }

    private readonly record struct BoxHeader(long Size, string Type, int HeaderSize);

    /// <summary>流式遍历：moov 无论在文件头部还是尾部，都能只读几百字节拿到 mvhd。</summary>
    public static DateTimeOffset? ReadVideoCaptureTime(string filePath)
    {
        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096,
                FileOptions.RandomAccess);
            SafeFileHandle handle = stream.SafeFileHandle;
            long fileSize = RandomAccess.GetLength(handle);

            long position = 0;
            while (position + 8 <= fileSize)
            {
                if (!TryReadBoxHeader(handle, position, fileSize, out var header))
                {
                    return null;
                }

                if (header.Type == "moov")
                {
                    long payloadStart = position + header.HeaderSize;
                    long moovEnd = position + header.Size;
                    long childPosition = payloadStart;
                    while (childPosition + 8 <= moovEnd)
                    {
                        if (!TryReadBoxHeader(handle, childPosition, moovEnd, out var child))
                        {
                            return null;
                        }

                        if (child.Type == "mvhd")
                        {
                            int payloadLength = (int)Math.Min(child.Size - child.HeaderSize, 20);
                            if (payloadLength <= 0)
                            {
                                return null;
                            }

                            byte[] payload = new byte[payloadLength];
                            int read = RandomAccess.Read(handle, payload, childPosition + child.HeaderSize);
                            if (read <= 0)
                            {
                                return null;
                            }

                            return ParseMvhdPayload(payload.AsSpan(0, read));
                        }

                        childPosition += child.Size;
                    }

                    return null;
                }

                position += header.Size;
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读取 position 处的 box 头；越界、截断或长度非法时返回 false。</summary>
    private static bool TryReadBoxHeader(SafeFileHandle handle, long position, long fileSize, out BoxHeader header)
    {
        header = default;
        if (position < 0 || position + 8 > fileSize)
        {
            return false;
        }

        Span<byte> buffer = stackalloc byte[16];
        int bytesRead = RandomAccess.Read(handle, buffer, position);
        if (bytesRead < 8)
        {
            return false;
        }

        long size = BinaryPrimitives.ReadUInt32BigEndian(buffer);
        string type = Encoding.ASCII.GetString(buffer.Slice(4, 4));
        int headerSize = 8;
        if (size == 1)
        {
            if (bytesRead < 16)
            {
                return false;
            }

            ulong large = BinaryPrimitives.ReadUInt64BigEndian(buffer.Slice(8, 8));
            if (large > (ulong)long.MaxValue)
            {
                return false;
            }

            size = (long)large;
            headerSize = 16;
        }
        else if (size == 0)
        {
            size = fileSize - position;
        }

        if (size < headerSize || size > fileSize - position)
        {
            return false;
        }

        header = new BoxHeader(size, type, headerSize);
        return true;
    }

    // ------------------------------------------------------------------ EXIF（JPEG / TIFF / PNG / WebP）

    /// <summary>读取文件前 2MB，按容器格式找 EXIF 并取 DateTimeOriginal（其次 CreateDate）。</summary>
    public static DateTimeOffset? ReadExifCaptureTime(string filePath)
    {
        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096,
                FileOptions.SequentialScan);
            long size = stream.Length;
            int readLength = (int)Math.Min(size, MaxExifReadBytes);
            if (readLength <= 0)
            {
                return null;
            }

            byte[] buffer = new byte[readLength];
            int total = 0;
            while (total < readLength)
            {
                int read = stream.Read(buffer, total, readLength - total);
                if (read <= 0)
                {
                    break;
                }

                total += read;
            }

            return ParseExifDate(buffer.AsSpan(0, total));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>从文件头部的字节中识别容器并解析 EXIF 拍摄时间。</summary>
    public static DateTimeOffset? ParseExifDate(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xD8)
        {
            return ReadJpegExifDate(data);
        }

        if (IsTiffHeader(data))
        {
            return ParseTiffExifDate(data);
        }

        if (data.Length >= 8 && data[..8].SequenceEqual(PngSignature))
        {
            return ReadPngExifDate(data);
        }

        if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return ReadWebpExifDate(data);
        }

        return null;
    }

    private static DateTimeOffset? ReadJpegExifDate(ReadOnlySpan<byte> data)
    {
        int pos = 2;
        while (pos < data.Length)
        {
            if (data[pos] != 0xFF)
            {
                break;
            }

            // 跳过填充的 0xFF 字节，取真正的标记
            int markerPos = pos + 1;
            while (markerPos < data.Length && data[markerPos] == 0xFF)
            {
                markerPos++;
            }

            if (markerPos >= data.Length)
            {
                break;
            }

            byte marker = data[markerPos];
            pos = markerPos + 1;

            if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
            {
                continue; // 无负载的标记
            }

            if (marker == 0xD9 || marker == 0xDA)
            {
                break; // EOI / SOS：之后是压缩图像数据
            }

            if (pos + 2 > data.Length)
            {
                break;
            }

            int segmentLength = (data[pos] << 8) | data[pos + 1];
            if (segmentLength < 2 || pos + segmentLength > data.Length)
            {
                break;
            }

            if (marker == 0xE1)
            {
                ReadOnlySpan<byte> payload = data.Slice(pos + 2, segmentLength - 2);
                if (payload.Length > 6 && payload[..6].SequenceEqual("Exif\0\0"u8))
                {
                    ReadOnlySpan<byte> tiff = payload[6..];
                    if (IsTiffHeader(tiff))
                    {
                        DateTimeOffset? parsed = ParseTiffExifDate(tiff);
                        if (parsed is not null)
                        {
                            return parsed;
                        }
                    }
                }
            }

            pos += segmentLength;
        }

        return null;
    }

    private static bool IsTiffHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8)
        {
            return false;
        }

        bool little = data[0] == 'I' && data[1] == 'I';
        bool big = data[0] == 'M' && data[1] == 'M';
        if (!little && !big)
        {
            return false;
        }

        ushort magic = little
            ? BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(2, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(data.Slice(2, 2));
        return magic == 42;
    }

    private readonly record struct IfdEntry(int Offset, ushort Tag, ushort Type, uint Count, int ValueFieldOffset);

    /// <summary>解析 TIFF 结构：优先 ExifIFD 中的 DateTimeOriginal，其次 CreateDate；IFD0 作为兜底。</summary>
    private static DateTimeOffset? ParseTiffExifDate(ReadOnlySpan<byte> tiff)
    {
        if (!IsTiffHeader(tiff))
        {
            return null;
        }

        bool little = tiff[0] == 'I';
        uint ifd0Offset = ReadU32(tiff, 4, little);
        if (ifd0Offset < 8 || ifd0Offset > (uint)(tiff.Length - 2))
        {
            return null;
        }

        DateTimeOffset? ifd0DateOriginal = null;
        DateTimeOffset? ifd0CreateDate = null;
        uint? exifIfdOffset = null;

        if (!TryReadIfd(tiff, (int)ifd0Offset, little, out List<IfdEntry> ifd0Entries))
        {
            return null;
        }

        foreach (IfdEntry entry in ifd0Entries)
        {
            switch (entry.Tag)
            {
                case 0x8769: // ExifIFDPointer
                    if (exifIfdOffset is null && TryReadUIntValue(tiff, entry, little, out uint pointer) && pointer != 0)
                    {
                        exifIfdOffset = pointer;
                    }

                    break;
                case 0x9003: // DateTimeOriginal
                    ifd0DateOriginal ??= ReadExifDateString(tiff, entry, little);
                    break;
                case 0x9004: // CreateDate
                    ifd0CreateDate ??= ReadExifDateString(tiff, entry, little);
                    break;
            }
        }

        DateTimeOffset? exifDateOriginal = null;
        DateTimeOffset? exifCreateDate = null;
        if (exifIfdOffset is uint exifOffset &&
            exifOffset >= 8 &&
            exifOffset <= (uint)(tiff.Length - 2) &&
            TryReadIfd(tiff, (int)exifOffset, little, out List<IfdEntry> exifEntries))
        {
            foreach (IfdEntry entry in exifEntries)
            {
                if (entry.Tag == 0x9003)
                {
                    exifDateOriginal ??= ReadExifDateString(tiff, entry, little);
                }
                else if (entry.Tag == 0x9004)
                {
                    exifCreateDate ??= ReadExifDateString(tiff, entry, little);
                }
            }
        }

        return exifDateOriginal ?? ifd0DateOriginal ?? exifCreateDate ?? ifd0CreateDate;
    }

    private static bool TryReadIfd(ReadOnlySpan<byte> tiff, int offset, bool little, out List<IfdEntry> entries)
    {
        entries = new List<IfdEntry>();
        if (offset < 0 || offset + 2 > tiff.Length)
        {
            return false;
        }

        ushort count = ReadU16(tiff, offset, little);
        long entriesStart = offset + 2L;
        long entriesEnd = entriesStart + count * 12L;
        if (entriesEnd > tiff.Length)
        {
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            int entryOffset = (int)(entriesStart + i * 12L);
            ushort tag = ReadU16(tiff, entryOffset, little);
            ushort type = ReadU16(tiff, entryOffset + 2, little);
            uint valueCount = ReadU32(tiff, entryOffset + 4, little);
            entries.Add(new IfdEntry(entryOffset, tag, type, valueCount, entryOffset + 8));
        }

        return true;
    }

    private static bool TryReadUIntValue(ReadOnlySpan<byte> tiff, IfdEntry entry, bool little, out uint value)
    {
        value = 0;
        if (entry.Count != 1)
        {
            return false;
        }

        if (entry.Type == 4 || entry.Type == 13) // LONG / IFD
        {
            value = ReadU32(tiff, entry.ValueFieldOffset, little);
            return true;
        }

        return false;
    }

    private static DateTimeOffset? ReadExifDateString(ReadOnlySpan<byte> tiff, IfdEntry entry, bool little)
    {
        if (entry.Type != 2 && entry.Type != 7) // ASCII / UNDEFINED
        {
            return null;
        }

        if (entry.Count == 0 || entry.Count > 64)
        {
            return null;
        }

        ReadOnlySpan<byte> bytes;
        if (entry.Count <= 4)
        {
            if (entry.ValueFieldOffset + 4 > tiff.Length)
            {
                return null;
            }

            bytes = tiff.Slice(entry.ValueFieldOffset, (int)entry.Count);
        }
        else
        {
            uint stringOffset = ReadU32(tiff, entry.ValueFieldOffset, little);
            if (stringOffset > (uint)tiff.Length || entry.Count > (uint)tiff.Length - stringOffset)
            {
                return null;
            }

            bytes = tiff.Slice((int)stringOffset, (int)entry.Count);
        }

        int terminator = bytes.IndexOf((byte)0);
        if (terminator >= 0)
        {
            bytes = bytes[..terminator];
        }

        string text = Encoding.Latin1.GetString(bytes).Trim();
        return ParseExifDateString(text);
    }

    /// <summary>解析 EXIF 日期字符串；EXIF 时间不含时区，按 exifr 的行为解释为本地时间。</summary>
    public static DateTimeOffset? ParseExifDateString(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        Match match = ExifDatePattern.Match(text);
        if (!match.Success)
        {
            return null;
        }

        int year = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        int month = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        int day = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        int hour = int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture);
        int minute = int.Parse(match.Groups[5].Value, CultureInfo.InvariantCulture);
        int second = int.Parse(match.Groups[6].Value, CultureInfo.InvariantCulture);

        if (month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(Math.Max(year, 1), month))
        {
            return null;
        }

        if (hour > 23 || minute > 59 || second > 59)
        {
            return null;
        }

        try
        {
            var local = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
            var offset = TimeZoneInfo.Local.GetUtcOffset(local);
            return new DateTimeOffset(local, offset).ToUniversalTime();
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static DateTimeOffset? ReadPngExifDate(ReadOnlySpan<byte> data)
    {
        int pos = 8;
        while (pos + 8 <= data.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos, 4));
            ReadOnlySpan<byte> type = data.Slice(pos + 4, 4);
            long dataStart = pos + 8L;
            if (dataStart + length + 4 > data.Length)
            {
                return null;
            }

            if (type.SequenceEqual("eXIf"u8))
            {
                ReadOnlySpan<byte> payload = data.Slice((int)dataStart, (int)length);
                if (payload.Length >= 6 && payload[..6].SequenceEqual("Exif\0\0"u8))
                {
                    payload = payload[6..];
                }

                return ParseTiffExifDate(payload);
            }

            if (type.SequenceEqual("IEND"u8))
            {
                return null;
            }

            pos = (int)(dataStart + length + 4);
        }

        return null;
    }

    private static DateTimeOffset? ReadWebpExifDate(ReadOnlySpan<byte> data)
    {
        int pos = 12;
        while (pos + 8 <= data.Length)
        {
            ReadOnlySpan<byte> fourcc = data.Slice(pos, 4);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos + 4, 4));
            long payloadStart = pos + 8L;
            if (payloadStart + size > data.Length)
            {
                return null;
            }

            if (fourcc.SequenceEqual("EXIF"u8))
            {
                ReadOnlySpan<byte> payload = data.Slice((int)payloadStart, (int)size);
                if (payload.Length >= 6 && payload[..6].SequenceEqual("Exif\0\0"u8))
                {
                    payload = payload[6..];
                }

                return ParseTiffExifDate(payload);
            }

            long next = payloadStart + size + (size & 1);
            if (next > int.MaxValue)
            {
                return null;
            }

            pos = (int)next;
        }

        return null;
    }

    private static ushort ReadU16(ReadOnlySpan<byte> data, int offset, bool little) => little
        ? BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2))
        : BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));

    private static uint ReadU32(ReadOnlySpan<byte> data, int offset, bool little) => little
        ? BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4))
        : BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));

    // ------------------------------------------------------------------ 统一入口

    /// <summary>拍摄时间优先：MP4/MOV/M4V 读 mvhd，图片读 EXIF，其余与失败时用文件修改时间。</summary>
    public static CaptureTimeResult ResolveTakenTime(string filePath, DateTimeOffset mtime)
    {
        string extension = Path.GetExtension(filePath).ToLowerInvariant();
        DateTimeOffset? captured = Mp4Extensions.Contains(extension)
            ? ReadVideoCaptureTime(filePath)
            : ReadExifCaptureTime(filePath);

        if (captured is { } time && IsSaneTime(time))
        {
            return new CaptureTimeResult(time, true);
        }

        return new CaptureTimeResult(mtime, false);
    }
}
