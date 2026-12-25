using System.IO;
using System.Text;

namespace DuquxianToolbox.Plugin.Organizer.Tests;

public class OrganizerCoreTests
{
    [Fact]
    public async Task BuildPlan_rejects_identical_source_and_output_directories()
    {
        using var ws = new TestWorkspace();
        OrganizerException ex = await Assert.ThrowsAsync<OrganizerException>(() => Task.Run(() => OrganizerCore.BuildPlan(ws.Root, ws.Root)));
        Assert.Contains("不能是同一个", ex.Message);
    }

    [Fact]
    public async Task BuildPlan_rejects_identical_windows_paths_with_different_letter_casing()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var ws = new TestWorkspace();
        OrganizerException ex = await Assert.ThrowsAsync<OrganizerException>(
            () => Task.Run(() => OrganizerCore.BuildPlan(ws.Root, ws.Root.ToUpperInvariant())));
        Assert.Contains("不能是同一个", ex.Message);
    }

    [Fact]
    public async Task BuildPlan_rejects_output_inside_source()
    {
        using var ws = new TestWorkspace();
        string nested = ws.Dir("out");
        OrganizerException ex = await Assert.ThrowsAsync<OrganizerException>(
            () => Task.Run(() => OrganizerCore.BuildPlan(ws.Root, nested)));
        Assert.Contains("内部", ex.Message);
    }

    [Fact]
    public async Task BuildPlan_classifies_by_mtime_fallback_skips_non_media_and_resolves_conflicts()
    {
        using var ws = new TestWorkspace();
        string source = ws.Dir("src");
        string output = ws.Dir("out");
        Directory.CreateDirectory(Path.Combine(output, "2024"));
        DateTime day = MediaFixtures.Midday2024May1;
        ws.MakeFile(Path.Combine(source, "IMG_1.JPG"), "a", day);
        ws.MakeFile(Path.Combine(source, "IMG_2.jpg"), "b", day);
        ws.MakeFile(Path.Combine(source, "notes.txt"), "c", day);
        ws.MakeFile(Path.Combine(output, "2024", "2024-05-01.jpg"), "existing");

        OrganizerPlan plan = await Task.Run(() => OrganizerCore.BuildPlan(source, output));

        Assert.Equal(1, plan.SkippedNonMedia);
        Assert.Equal(2, plan.Items.Count);
        foreach (OrganizerPlanItem item in plan.Items)
        {
            Assert.Equal("2024", item.Year);
            Assert.Equal(OrganizerTimeSource.File, item.TimeSource);
        }

        string[] names = plan.Items.Select(item => item.TargetName).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "2024-05-01-2.jpg", "2024-05-01-3.jpg" }, names);
        foreach (OrganizerPlanItem item in plan.Items)
        {
            Assert.Equal(Path.Combine(output, "2024", item.TargetName), item.TargetPath);
        }

        // 公开计划不暴露内部快照字段
        Assert.Null(typeof(OrganizerPlanItem).GetProperty("Size"));
        Assert.Null(typeof(OrganizerPlanItem).GetProperty("MTimeTicks"));
    }

    [Fact]
    public async Task BuildPlan_uses_exif_DateTimeOriginal_for_images()
    {
        using var ws = new TestWorkspace();
        string source = ws.Dir("src");
        string output = ws.Dir("out");
        ws.MakeFile(Path.Combine(source, "photo.jpg"), MediaFixtures.SampleExifJpeg("2024:05:01 12:34:56"), new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Local));

        OrganizerPlan plan = await Task.Run(() => OrganizerCore.BuildPlan(source, output));

        OrganizerPlanItem item = Assert.Single(plan.Items);
        Assert.Equal(OrganizerTimeSource.Captured, item.TimeSource);
        Assert.Equal("2024-05-01.jpg", item.TargetName);
        Assert.Equal("2024", item.Year);
    }

    [Fact]
    public async Task BuildPlan_uses_mp4_mvhd_creation_time_as_captured_time()
    {
        using var ws = new TestWorkspace();
        string source = ws.Dir("src");
        string output = ws.Dir("out");
        ws.MakeFile(
            Path.Combine(source, "clip.mp4"),
            MediaFixtures.SampleMp4(MediaFixtures.MvhdEpochOffset + MediaFixtures.Unix2023_03_15),
            new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Local));

        OrganizerPlan plan = await Task.Run(() => OrganizerCore.BuildPlan(source, output));

        OrganizerPlanItem item = Assert.Single(plan.Items);
        Assert.Equal(OrganizerTimeSource.Captured, item.TimeSource);
        DateTime expectedLocal = DateTimeOffset.FromUnixTimeMilliseconds((long)MediaFixtures.Unix2023_03_15 * 1000).LocalDateTime;
        Assert.Equal(expectedLocal.Year.ToString(), item.Year);
        Assert.Equal($"{OrganizerCore.FormatDateName(expectedLocal)}.mp4", item.TargetName);
    }

    [Fact]
    public async Task BuildPlan_skips_dot_files_directories_and_non_media_without_counting_them_as_skipped()
    {
        using var ws = new TestWorkspace();
        string source = ws.Dir("src");
        string output = ws.Dir("out");
        DateTime day = MediaFixtures.Midday2024May1;
        ws.MakeFile(Path.Combine(source, ".hidden.jpg"), "x", day);
        ws.MakeFile(Path.Combine(source, "a.jpg"), "a", day);
        ws.MakeFile(Path.Combine(source, "b.txt"), "b", day);
        Directory.CreateDirectory(Path.Combine(source, "folder.jpg"));

        OrganizerPlan plan = await Task.Run(() => OrganizerCore.BuildPlan(source, output));

        OrganizerPlanItem item = Assert.Single(plan.Items);
        Assert.Equal("a.jpg", item.FileName);
        Assert.Equal(1, plan.SkippedNonMedia);
    }

    [Fact]
    public async Task BuildPlan_tracks_progress_and_honors_cancellation()
    {
        using var ws = new TestWorkspace();
        string source = ws.Dir("src");
        string output = ws.Dir("out");
        DateTime day = MediaFixtures.Midday2024May1;
        ws.MakeFile(Path.Combine(source, "a.jpg"), "a", day);
        ws.MakeFile(Path.Combine(source, "b.jpg"), "b", day);

        var reports = new List<OrganizerProgress>();
        OrganizerCore.BuildPlanSnapshot(source, output, new SyncProgress<OrganizerProgress>(reports.Add));
        Assert.Equal(3, reports.Count);
        Assert.Equal((0, 2), (reports[0].Completed, reports[0].Total));
        Assert.Equal((2, 2), (reports[2].Completed, reports[2].Total));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => OrganizerCore.BuildPlanSnapshot(source, output, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task ExecutePlan_moves_files_into_year_folders_with_content_preserved()
    {
        using var ws = new TestWorkspace();
        string source = ws.Dir("src");
        string output = Path.Combine(ws.Root, "out");
        DateTime day = MediaFixtures.Midday2024May1;
        ws.MakeFile(Path.Combine(source, "IMG_1.jpg"), "photo-data", day);

        OrganizerExecuteResult result = await Task.Run(() => OrganizerCore.ExecutePlan(source, output));

        Assert.Equal(1, result.Moved);
        Assert.Empty(result.Failed);
        Assert.Equal("photo-data", File.ReadAllText(Path.Combine(output, "2024", "2024-05-01.jpg"), Encoding.UTF8));
        Assert.False(File.Exists(Path.Combine(source, "IMG_1.jpg")));
        Assert.Empty(Directory.GetFiles(source));
    }

    [Fact]
    public async Task ExecutePlan_collects_per_file_failures_without_aborting_the_rest()
    {
        using var ws = new TestWorkspace();
        string source = ws.Dir("src");
        string output = ws.Dir("out");
        ws.MakeFile(Path.Combine(source, "good.jpg"), "a", MediaFixtures.Midday2024May1);
        ws.MakeFile(Path.Combine(source, "bad.jpg"), "b", new DateTime(2025, 5, 2, 12, 0, 0, DateTimeKind.Local));
        // 让 2025 年份路径被普通文件占用，mkdir 必然失败
        ws.MakeFile(Path.Combine(output, "2025"), "occupied");

        OrganizerExecuteResult result = await Task.Run(() => OrganizerCore.ExecutePlan(source, output));

        Assert.Equal(1, result.Moved);
        OrganizerFailure failure = Assert.Single(result.Failed);
        Assert.Equal("bad.jpg", failure.FileName);
        Assert.False(string.IsNullOrWhiteSpace(failure.Error));
        // 失败文件留在原地
        Assert.True(File.Exists(Path.Combine(source, "bad.jpg")));
    }

    [Fact]
    public void MoveFile_falls_back_to_copy_when_rename_reports_cross_device()
    {
        using var ws = new TestWorkspace();
        string source = ws.MakeFile(Path.Combine(ws.Root, "src", "a.bin"), "hello-cross-volume");
        string target = Path.Combine(ws.Root, "out", "2024", "2024-05-01.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        int renameCalls = 0;
        Action<string, string> rename = (from, to) =>
        {
            renameCalls += 1;
            if (renameCalls == 1)
            {
                throw new IOException("cross-device", unchecked((int)0x80070011));
            }

            File.Move(from, to);
        };

        OrganizerCore.MoveFile(source, target, rename);

        Assert.Equal(2, renameCalls);
        Assert.False(File.Exists(source));
        Assert.Equal("hello-cross-volume", File.ReadAllText(target));
        Assert.Empty(Directory.GetFiles(ws.Root, "*.partial-*", SearchOption.AllDirectories));
    }

    [Fact]
    public void MoveFile_cleans_up_temporary_copy_and_keeps_source_when_final_rename_fails()
    {
        using var ws = new TestWorkspace();
        string source = ws.MakeFile(Path.Combine(ws.Root, "src", "a.bin"), "payload");
        string target = Path.Combine(ws.Root, "out", "2024", "2024-05-01.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        int renameCalls = 0;
        Action<string, string> rename = (from, to) =>
        {
            renameCalls += 1;
            if (renameCalls == 1)
            {
                throw new IOException("cross-device", unchecked((int)0x80070011));
            }

            throw new IOException("target locked");
        };

        IOException ex = Assert.Throws<IOException>(() => OrganizerCore.MoveFile(source, target, rename));

        Assert.Equal("target locked", ex.Message);
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(target));
        Assert.Empty(Directory.GetFiles(ws.Root, "*.partial-*", SearchOption.AllDirectories));
    }

    [Fact]
    public void MoveFile_does_not_fall_back_for_unrelated_errors()
    {
        using var ws = new TestWorkspace();
        string source = ws.MakeFile(Path.Combine(ws.Root, "src", "a.bin"), "payload");
        string target = Path.Combine(ws.Root, "out", "a.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        int renameCalls = 0;
        Action<string, string> rename = (_, _) =>
        {
            renameCalls += 1;
            throw new IOException("access denied", unchecked((int)0x80070005));
        };

        Assert.Throws<IOException>(() => OrganizerCore.MoveFile(source, target, rename));
        Assert.Equal(1, renameCalls);
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(target));
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
