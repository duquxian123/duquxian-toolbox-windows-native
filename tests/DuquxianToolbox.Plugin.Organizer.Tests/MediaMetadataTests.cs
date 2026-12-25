using System.IO;

namespace DuquxianToolbox.Plugin.Organizer.Tests;

public class MediaMetadataTests
{
    // ------------------------------------------------------------------ 类型识别

    [Theory]
    [InlineData("IMG_0001.JPG", true)]
    [InlineData("video.Mp4", true)]
    [InlineData("clip.mov", true)]
    [InlineData("photo.heic", true)]
    [InlineData("notes.txt", false)]
    [InlineData("archive.zip", false)]
    [InlineData("no-extension", false)]
    public void IsMediaFile_recognizes_image_and_video_extensions_case_insensitively(string fileName, bool expected)
    {
        Assert.Equal(expected, OrganizerCore.IsMediaFile(fileName));
    }

    // ------------------------------------------------------------------ 日期名与冲突分配

    [Fact]
    public void FormatDateName_formats_as_YYYY_MM_DD_with_zero_padding()
    {
        Assert.Equal("2024-01-05", OrganizerCore.FormatDateName(new DateTime(2024, 0 + 1, 5)));
        Assert.Equal("2023-12-31", OrganizerCore.FormatDateName(new DateTime(2023, 11 + 1, 31)));
    }

    [Fact]
    public void AllocateTargetName_returns_the_plain_name_when_free()
    {
        Assert.Equal("2024-05-01.jpg", OrganizerCore.AllocateTargetName("2024-05-01", ".JPG", new HashSet<string>()));
    }

    [Fact]
    public void AllocateTargetName_appends_numbers_against_taken_names_case_insensitively_and_records_them()
    {
        var taken = new HashSet<string> { "2024-05-01.jpg" };
        Assert.Equal("2024-05-01-2.jpg", OrganizerCore.AllocateTargetName("2024-05-01", ".jpg", taken));
        Assert.Equal("2024-05-01-3.jpg", OrganizerCore.AllocateTargetName("2024-05-01", ".jpg", taken));
        Assert.Equal("2024-05-01-4.jpg", OrganizerCore.AllocateTargetName("2024-05-01", ".jpg", taken));
    }

    // ------------------------------------------------------------------ mvhd

    [Fact]
    public void ParseMvhdPayload_parses_version_0_payload()
    {
        byte[] payload = MediaFixtures.MvhdPayload(0, MediaFixtures.MvhdEpochOffset + MediaFixtures.Unix2023_03_15);
        DateTimeOffset? parsed = MediaMetadata.ParseMvhdPayload(payload);
        Assert.NotNull(parsed);
        Assert.Equal((long)MediaFixtures.Unix2023_03_15 * 1000, parsed!.Value.ToUnixTimeMilliseconds());
    }

    [Fact]
    public void ParseMvhdPayload_parses_version_1_payload()
    {
        byte[] payload = MediaFixtures.MvhdPayload(1, MediaFixtures.MvhdEpochOffset + MediaFixtures.Unix2023_03_15);
        DateTimeOffset? parsed = MediaMetadata.ParseMvhdPayload(payload);
        Assert.NotNull(parsed);
        Assert.Equal((long)MediaFixtures.Unix2023_03_15 * 1000, parsed!.Value.ToUnixTimeMilliseconds());
    }

    [Fact]
    public void ParseMvhdPayload_returns_null_for_invalid_payloads()
    {
        Assert.Null(MediaMetadata.ParseMvhdPayload(new byte[4]));

        byte[] badVersion = MediaFixtures.MvhdPayload(0, MediaFixtures.MvhdEpochOffset + MediaFixtures.Unix2023_03_15);
        badVersion[0] = 2;
        Assert.Null(MediaMetadata.ParseMvhdPayload(badVersion));

        // version 1 但不足 12 字节
        byte[] truncatedV1 = MediaFixtures.MvhdPayload(1, MediaFixtures.MvhdEpochOffset + MediaFixtures.Unix2023_03_15)[..8];
        Assert.Null(MediaMetadata.ParseMvhdPayload(truncatedV1));

        // 版本 1 的超大秒数（超出 C# 可表示范围）不应抛异常
        byte[] huge = new byte[112];
        huge[0] = 1;
        for (int i = 4; i < 12; i++)
        {
            huge[i] = 0xFF;
        }

        Assert.Null(MediaMetadata.ParseMvhdPayload(huge));
    }

    // ------------------------------------------------------------------ 视频拍摄时间

    [Fact]
    public void ResolveTakenTime_reads_mvhd_when_moov_is_at_the_head()
    {
        using var ws = new TestWorkspace();
        string file = ws.MakeFile(
            Path.Combine(ws.Root, "head.mp4"),
            MediaFixtures.SampleMp4(MediaFixtures.MvhdEpochOffset + MediaFixtures.Unix2023_03_15),
            new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Local));
        DateTimeOffset mtime = new(2019, 1, 1, 0, 0, 0, TimeSpan.Zero);

        CaptureTimeResult result = MediaMetadata.ResolveTakenTime(file, mtime);
        Assert.True(result.Captured);
        Assert.Equal((long)MediaFixtures.Unix2023_03_15 * 1000, result.TakenAt.ToUnixTimeMilliseconds());
    }

    [Fact]
    public void ResolveTakenTime_reads_mvhd_when_moov_is_at_the_end_of_the_file()
    {
        using var ws = new TestWorkspace();
        string file = ws.MakeFile(
            Path.Combine(ws.Root, "tail.mp4"),
            MediaFixtures.SampleMp4MoovAtEnd(MediaFixtures.MvhdEpochOffset + MediaFixtures.Unix2023_03_15),
            new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Local));
        DateTimeOffset mtime = new(2019, 1, 1, 0, 0, 0, TimeSpan.Zero);

        CaptureTimeResult result = MediaMetadata.ResolveTakenTime(file, mtime);
        Assert.True(result.Captured);
        Assert.Equal((long)MediaFixtures.Unix2023_03_15 * 1000, result.TakenAt.ToUnixTimeMilliseconds());
    }

    [Fact]
    public void ResolveTakenTime_reads_version_1_mvhd_and_mov_extension()
    {
        using var ws = new TestWorkspace();
        string file = ws.MakeFile(
            Path.Combine(ws.Root, "clip.mov"),
            MediaFixtures.SampleMp4(MediaFixtures.MvhdEpochOffset + MediaFixtures.Unix2023_03_15, version: 1),
            new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Local));

        CaptureTimeResult result = MediaMetadata.ResolveTakenTime(file, new DateTimeOffset(2019, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.True(result.Captured);
        Assert.Equal((long)MediaFixtures.Unix2023_03_15 * 1000, result.TakenAt.ToUnixTimeMilliseconds());
    }

    [Fact]
    public void ResolveTakenTime_falls_back_to_mtime_when_there_is_no_moov_box()
    {
        using var ws = new TestWorkspace();
        string file = ws.MakeFile(Path.Combine(ws.Root, "broken.mp4"), "not a video file at all");
        var mtime = new DateTimeOffset(new DateTime(2024, 5, 1, 12, 0, 0, DateTimeKind.Local));

        CaptureTimeResult result = MediaMetadata.ResolveTakenTime(file, mtime);
        Assert.False(result.Captured);
        Assert.Equal(mtime, result.TakenAt);
    }

    // ------------------------------------------------------------------ 时间合理性

    [Fact]
    public void IsSaneTime_rejects_times_before_1990_and_in_the_future()
    {
        var before1990 = new DateTimeOffset(new DateTime(1989, 12, 31, 23, 59, 59, DateTimeKind.Local));
        Assert.False(MediaMetadata.IsSaneTime(before1990));
        Assert.False(MediaMetadata.IsSaneTime(DateTimeOffset.UtcNow.AddMinutes(1)));
        Assert.True(MediaMetadata.IsSaneTime(new DateTimeOffset(new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Local))));
        Assert.False(MediaMetadata.IsSaneTime(double.NaN));
        Assert.False(MediaMetadata.IsSaneTime(double.PositiveInfinity));
    }

    // ------------------------------------------------------------------ EXIF

    [Fact]
    public void ResolveTakenTime_reads_jpeg_exif_DateTimeOriginal_as_local_time()
    {
        using var ws = new TestWorkspace();
        string file = ws.MakeFile(Path.Combine(ws.Root, "photo.jpg"), MediaFixtures.SampleExifJpeg("2024:05:01 12:34:56"));
        var mtime = new DateTimeOffset(new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var expected = new DateTimeOffset(new DateTime(2024, 5, 1, 12, 34, 56, DateTimeKind.Local)).ToUniversalTime();

        CaptureTimeResult result = MediaMetadata.ResolveTakenTime(file, mtime);
        Assert.True(result.Captured);
        Assert.Equal(expected, result.TakenAt);
    }

    [Fact]
    public void ResolveTakenTime_falls_back_to_CreateDate_when_DateTimeOriginal_is_missing()
    {
        using var ws = new TestWorkspace();
        string file = ws.MakeFile(Path.Combine(ws.Root, "photo.jpg"), MediaFixtures.SampleExifJpeg("2023:11:02 08:09:10", tag: 0x9004));
        var expected = new DateTimeOffset(new DateTime(2023, 11, 2, 8, 9, 10, DateTimeKind.Local)).ToUniversalTime();

        CaptureTimeResult result = MediaMetadata.ResolveTakenTime(file, DateTimeOffset.UtcNow.AddDays(-100));
        Assert.True(result.Captured);
        Assert.Equal(expected, result.TakenAt);
    }

    [Fact]
    public void ResolveTakenTime_reads_big_endian_tiff()
    {
        using var ws = new TestWorkspace();
        string file = ws.MakeFile(Path.Combine(ws.Root, "scan.tif"), MediaFixtures.SampleTiff("2022:01:02 03:04:05", littleEndian: false));
        var expected = new DateTimeOffset(new DateTime(2022, 1, 2, 3, 4, 5, DateTimeKind.Local)).ToUniversalTime();

        CaptureTimeResult result = MediaMetadata.ResolveTakenTime(file, DateTimeOffset.UtcNow.AddDays(-100));
        Assert.True(result.Captured);
        Assert.Equal(expected, result.TakenAt);
    }

    [Fact]
    public void ResolveTakenTime_reads_png_eXIf_and_webp_exif()
    {
        var expected = new DateTimeOffset(new DateTime(2021, 7, 8, 9, 10, 11, DateTimeKind.Local)).ToUniversalTime();
        using var ws = new TestWorkspace();
        string png = ws.MakeFile(Path.Combine(ws.Root, "a.png"), MediaFixtures.SampleExifPng("2021:07:08 09:10:11"));
        string webp = ws.MakeFile(Path.Combine(ws.Root, "b.webp"), MediaFixtures.SampleExifWebp("2021:07:08 09:10:11"));

        CaptureTimeResult pngResult = MediaMetadata.ResolveTakenTime(png, DateTimeOffset.UtcNow.AddDays(-100));
        CaptureTimeResult webpResult = MediaMetadata.ResolveTakenTime(webp, DateTimeOffset.UtcNow.AddDays(-100));

        Assert.True(pngResult.Captured);
        Assert.Equal(expected, pngResult.TakenAt);
        Assert.True(webpResult.Captured);
        Assert.Equal(expected, webpResult.TakenAt);
    }

    [Fact]
    public void ResolveTakenTime_ignores_unsane_exif_times_and_falls_back_to_mtime()
    {
        using var ws = new TestWorkspace();
        var mtime = new DateTimeOffset(new DateTime(2024, 5, 1, 12, 0, 0, DateTimeKind.Local)).ToUniversalTime();
        string tooOld = ws.MakeFile(Path.Combine(ws.Root, "old.jpg"), MediaFixtures.SampleExifJpeg("1980:01:01 00:00:00"));
        string future = ws.MakeFile(
            Path.Combine(ws.Root, "future.jpg"),
            MediaFixtures.SampleExifJpeg(DateTime.Now.AddYears(2).ToString("yyyy:MM:dd HH:mm:ss")));

        CaptureTimeResult oldResult = MediaMetadata.ResolveTakenTime(tooOld, mtime);
        CaptureTimeResult futureResult = MediaMetadata.ResolveTakenTime(future, mtime);

        Assert.False(oldResult.Captured);
        Assert.Equal(mtime, oldResult.TakenAt);
        Assert.False(futureResult.Captured);
        Assert.Equal(mtime, futureResult.TakenAt);
    }

    [Fact]
    public void ResolveTakenTime_falls_back_to_mtime_for_invalid_or_missing_exif()
    {
        using var ws = new TestWorkspace();
        var mtime = new DateTimeOffset(new DateTime(2024, 5, 1, 12, 0, 0, DateTimeKind.Local)).ToUniversalTime();
        string garbage = ws.MakeFile(Path.Combine(ws.Root, "garbage.jpg"), new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
        string invalidDate = ws.MakeFile(Path.Combine(ws.Root, "bad-date.jpg"), MediaFixtures.SampleExifJpeg("2024:13:40 25:61:61"));
        string truncatedTiff = ws.MakeFile(Path.Combine(ws.Root, "short.tiff"), new byte[] { (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1 });

        Assert.False(MediaMetadata.ResolveTakenTime(garbage, mtime).Captured);
        Assert.False(MediaMetadata.ResolveTakenTime(invalidDate, mtime).Captured);
        Assert.False(MediaMetadata.ResolveTakenTime(truncatedTiff, mtime).Captured);
        Assert.False(MediaMetadata.ResolveTakenTime(Path.Combine(ws.Root, "missing.jpg"), mtime).Captured);
    }

    [Fact]
    public void ParseExifDateString_accepts_timezone_less_formats_and_rejects_garbage()
    {
        var expected = new DateTimeOffset(new DateTime(2024, 5, 1, 12, 34, 56, DateTimeKind.Local)).ToUniversalTime();
        Assert.Equal(expected, MediaMetadata.ParseExifDateString("2024:05:01 12:34:56"));
        Assert.Equal(expected, MediaMetadata.ParseExifDateString("2024-05-01T12:34:56.123"));
        Assert.Null(MediaMetadata.ParseExifDateString("  "));
        Assert.Null(MediaMetadata.ParseExifDateString("not a date"));
        Assert.Null(MediaMetadata.ParseExifDateString("2024:02:30 10:00:00"));
    }
}
