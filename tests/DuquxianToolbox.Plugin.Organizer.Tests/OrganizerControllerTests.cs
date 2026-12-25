using System.IO;
using System.Text;

namespace DuquxianToolbox.Plugin.Organizer.Tests;

public class OrganizerControllerTests
{
    // ------------------------------------------------------------------ ApprovedDirectories

    [Fact]
    public void ApprovedDirectories_normalizes_paths_and_rejects_unapproved_or_nested_directories()
    {
        using var ws = new TestWorkspace();
        string dir = Path.Combine(ws.Root, "approved");
        Directory.CreateDirectory(dir);
        var approved = new ApprovedDirectories(new[] { dir });

        Assert.True(approved.IsApproved(dir));
        Assert.Equal(MoveAccess.NormalizeDirectory(dir), approved.AssertApproved(dir));
        Assert.False(approved.IsApproved(Path.Combine(dir, "child")));
        Assert.False(approved.IsApproved($"{dir}-sibling"));
        Assert.Contains("目录未通过选择确认", Assert.Throws<OrganizerException>(() => approved.AssertApproved(Path.Combine(ws.Root, "other"))).Message);
        Assert.Contains("目录未通过选择确认", Assert.Throws<OrganizerException>(() => approved.AssertApproved("")).Message);
    }

    [Fact]
    public void ApprovedDirectories_accepts_directory_selected_with_different_casing_on_windows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var ws = new TestWorkspace();
        string dir = Path.Combine(ws.Root, "Approved");
        Directory.CreateDirectory(dir);
        var approved = new ApprovedDirectories(new[] { dir.ToUpperInvariant() });
        Assert.True(approved.IsApproved(dir.ToLowerInvariant()));
    }

    // ------------------------------------------------------------------ PreviewStore

    [Fact]
    public void PreviewStore_issues_one_shot_preview_ids_and_invalidates_the_previous_one()
    {
        using var ws = new TestWorkspace();
        (string source, string output) = MakePluginDirectories(ws);
        ws.MakeFile(Path.Combine(source, "a.jpg"), "a", MediaFixtures.Midday2024May1);

        var store = new PreviewStore();
        OrganizerPlanSnapshot snapshot = OrganizerCore.BuildPlanSnapshot(source, output);
        OrganizerPlan first = store.Create(snapshot);
        Assert.False(string.IsNullOrEmpty(first.PreviewId));
        Assert.Same(snapshot, store.Take(first.PreviewId));
        Assert.Contains("预览已失效", Assert.Throws<OrganizerException>(() => store.Take(first.PreviewId)).Message);

        OrganizerPlan second = store.Create(snapshot);
        OrganizerPlan third = store.Create(snapshot);
        Assert.NotEqual(second.PreviewId, third.PreviewId);
        Assert.Contains("预览已失效", Assert.Throws<OrganizerException>(() => store.Take(second.PreviewId)).Message);
        Assert.Same(snapshot, store.Take(third.PreviewId));

        // 计划条目不含内部身份字段
        OrganizerPlanItem planItem = Assert.Single(first.Items);
        Assert.Null(typeof(OrganizerPlanItem).GetProperty("Size"));
        Assert.Null(typeof(OrganizerPlanItem).GetProperty("MTimeTicks"));
        Assert.Equal(OrganizerCore.FormatDateName(MediaFixtures.Midday2024May1), planItem.TargetName.Split('.')[0]);
    }

    // ------------------------------------------------------------------ 媒体整理预览凭证与快照校验

    [Fact]
    public async Task Moves_only_confirmed_files_after_preview_and_rejects_reusing_the_preview_id()
    {
        using var ws = new TestWorkspace();
        (string source, string output) = MakePluginDirectories(ws);
        DateTime day = MediaFixtures.Midday2024May1;
        ws.MakeFile(Path.Combine(source, "IMG_1.jpg"), "photo-data", day);
        ws.MakeFile(Path.Combine(source, "notes.txt"), "skip", day);
        var context = new TestToolContext(Path.Combine(ws.Root, "user-data"));
        var plugin = new OrganizerController(context);
        try
        {
            Assert.Equal(MoveAccess.NormalizeDirectory(source), ChooseViaDialog(plugin, "source", source));
            Assert.Equal(MoveAccess.NormalizeDirectory(output), ChooseViaDialog(plugin, "output", output));

            OrganizerPlan plan = await Task.Run(() => plugin.Scan(source, output));
            Assert.False(string.IsNullOrEmpty(plan.PreviewId));
            OrganizerPlanItem item = Assert.Single(plan.Items);
            Assert.Null(typeof(OrganizerPlanItem).GetProperty("Size"));
            Assert.Null(typeof(OrganizerPlanItem).GetProperty("MTimeTicks"));

            OrganizerExecuteResult result = await Task.Run(() => plugin.Execute(plan.PreviewId, source, output));
            Assert.Equal(1, result.Moved);
            Assert.Empty(result.Failed);
            Assert.Equal(1, result.SkippedNonMedia);
            Assert.Equal(new[] { "notes.txt" }, ListDirectory(source));
            Assert.Equal("photo-data", File.ReadAllText(Path.Combine(output, "2024", "2024-05-01.jpg"), Encoding.UTF8));

            OrganizerException reuse = await Assert.ThrowsAsync<OrganizerException>(
                () => Task.Run(() => plugin.Execute(plan.PreviewId, source, output)));
            Assert.Contains("预览已失效，请重新扫描", reuse.Message);
        }
        finally
        {
            plugin.Stop();
        }
    }

    private static async Task ExpectRejectedAfterMutation(TestWorkspace ws, Action<string, string, string> mutate)
    {
        (string source, string output) = MakePluginDirectories(ws);
        string photo = Path.Combine(source, "photo.jpg");
        ws.MakeFile(photo, MediaFixtures.SampleExifJpeg("2024:05:01 12:34:56"), new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Local));
        var context = new TestToolContext(Path.Combine(ws.Root, "user-data"));
        var plugin = new OrganizerController(context);
        try
        {
            ChooseViaDialog(plugin, "source", source);
            ChooseViaDialog(plugin, "output", output);
            OrganizerPlan plan = await Task.Run(() => plugin.Scan(source, output));
            Assert.Single(plan.Items);
            mutate(source, output, photo);
            string[] sourceBefore = ListDirectory(source).OrderBy(name => name, StringComparer.Ordinal).ToArray();

            OrganizerException changed = await Assert.ThrowsAsync<OrganizerException>(
                () => Task.Run(() => plugin.Execute(plan.PreviewId, source, output)));
            Assert.Contains("源文件夹内容已发生变化，请重新扫描预览后再整理", changed.Message);
            Assert.Equal(sourceBefore, ListDirectory(source).OrderBy(name => name, StringComparer.Ordinal).ToArray());
            Assert.Empty(ListDirectory(output));

            OrganizerException reuse = await Assert.ThrowsAsync<OrganizerException>(
                () => Task.Run(() => plugin.Execute(plan.PreviewId, source, output)));
            Assert.Contains("预览已失效，请重新扫描", reuse.Message);
        }
        finally
        {
            plugin.Stop();
        }
    }

    [Fact]
    public async Task Rejects_execution_after_a_new_file_appears()
    {
        using var ws = new TestWorkspace();
        await ExpectRejectedAfterMutation(ws, (source, _, _) =>
            ws.MakeFile(Path.Combine(source, "new.jpg"), "new-file", new DateTime(2024, 5, 2, 12, 0, 0, DateTimeKind.Local)));
    }

    [Fact]
    public async Task Rejects_execution_after_a_confirmed_file_is_deleted()
    {
        using var ws = new TestWorkspace();
        await ExpectRejectedAfterMutation(ws, (_, _, photo) => File.Delete(photo));
    }

    [Fact]
    public async Task Rejects_execution_after_a_confirmed_file_is_renamed()
    {
        using var ws = new TestWorkspace();
        await ExpectRejectedAfterMutation(ws, (source, _, photo) => File.Move(photo, Path.Combine(source, "renamed.jpg")));
    }

    [Fact]
    public async Task Rejects_execution_after_a_files_mtime_changes_even_if_the_target_stays_the_same()
    {
        using var ws = new TestWorkspace();
        await ExpectRejectedAfterMutation(ws, (_, _, photo) =>
        {
            var changed = new DateTime(2020, 1, 1, 12, 0, 0, DateTimeKind.Local);
            File.SetLastWriteTime(photo, changed);
        });
    }

    [Fact]
    public async Task Rejects_execution_after_a_files_size_changes_even_if_the_target_stays_the_same()
    {
        using var ws = new TestWorkspace();
        await ExpectRejectedAfterMutation(ws, (_, _, photo) =>
        {
            DateTime originalMtimeUtc = File.GetLastWriteTimeUtc(photo);
            File.AppendAllText(photo, "x");
            // 只恢复修改时间，大小变化仍应被快照校验发现
            File.SetLastWriteTimeUtc(photo, originalMtimeUtc);
        });
    }

    [Fact]
    public async Task Invalidates_the_previous_preview_id_when_scanning_again()
    {
        using var ws = new TestWorkspace();
        (string source, string output) = MakePluginDirectories(ws);
        ws.MakeFile(Path.Combine(source, "a.jpg"), "a", MediaFixtures.Midday2024May1);
        var plugin = new OrganizerController(new TestToolContext(Path.Combine(ws.Root, "user-data")));
        try
        {
            ChooseViaDialog(plugin, "source", source);
            ChooseViaDialog(plugin, "output", output);
            OrganizerPlan first = await Task.Run(() => plugin.Scan(source, output));
            OrganizerPlan second = await Task.Run(() => plugin.Scan(source, output));
            Assert.NotEqual(first.PreviewId, second.PreviewId);

            OrganizerException stale = await Assert.ThrowsAsync<OrganizerException>(
                () => Task.Run(() => plugin.Execute(first.PreviewId, source, output)));
            Assert.Contains("预览已失效，请重新扫描", stale.Message);

            OrganizerExecuteResult result = await Task.Run(() => plugin.Execute(second.PreviewId, source, output));
            Assert.Equal(1, result.Moved);
        }
        finally
        {
            plugin.Stop();
        }
    }

    [Fact]
    public async Task Invalidates_the_preview_id_when_cancel_preview_is_called()
    {
        using var ws = new TestWorkspace();
        (string source, string output) = MakePluginDirectories(ws);
        ws.MakeFile(Path.Combine(source, "a.jpg"), "a", MediaFixtures.Midday2024May1);
        var plugin = new OrganizerController(new TestToolContext(Path.Combine(ws.Root, "user-data")));
        try
        {
            ChooseViaDialog(plugin, "source", source);
            ChooseViaDialog(plugin, "output", output);
            OrganizerPlan plan = await Task.Run(() => plugin.Scan(source, output));
            plugin.CancelPreview(plan.PreviewId);
            plugin.CancelPreview("not-exists");
            plugin.CancelPreview(null);
            plugin.CancelPreview("   ");

            OrganizerException stale = await Assert.ThrowsAsync<OrganizerException>(
                () => Task.Run(() => plugin.Execute(plan.PreviewId, source, output)));
            Assert.Contains("预览已失效，请重新扫描", stale.Message);
            Assert.Equal(new[] { "a.jpg" }, ListDirectory(source));
        }
        finally
        {
            plugin.Stop();
        }
    }

    [Fact]
    public async Task Rejects_directories_not_confirmed_by_the_chooser_and_does_not_use_loose_prefix_matching()
    {
        using var ws = new TestWorkspace();
        (string source, string output) = MakePluginDirectories(ws);
        ws.MakeFile(Path.Combine(source, "a.jpg"), "a", MediaFixtures.Midday2024May1);
        var plugin = new OrganizerController(new TestToolContext(Path.Combine(ws.Root, "user-data")));
        try
        {
            OrganizerException unapproved = await Assert.ThrowsAsync<OrganizerException>(
                () => Task.Run(() => plugin.Scan(source, output)));
            Assert.Contains("目录未通过选择确认", unapproved.Message);

            ChooseViaDialog(plugin, "source", source);
            ChooseViaDialog(plugin, "output", output);
            string nested = ws.Dir(Path.Combine("src", "nested"));
            OrganizerException nestedScan = await Assert.ThrowsAsync<OrganizerException>(
                () => Task.Run(() => plugin.Scan(nested, output)));
            Assert.Contains("目录未通过选择确认", nestedScan.Message);

            OrganizerPlan plan = await Task.Run(() => plugin.Scan(source, output));
            OrganizerException nestedExecute = await Assert.ThrowsAsync<OrganizerException>(
                () => Task.Run(() => plugin.Execute(plan.PreviewId, nested, output)));
            Assert.Contains("目录未通过选择确认", nestedExecute.Message);

            // 凭证在参数校验失败时不会被消耗，仍可用正确目录执行
            OrganizerExecuteResult result = await Task.Run(() => plugin.Execute(plan.PreviewId, source, output));
            Assert.Equal(1, result.Moved);
        }
        finally
        {
            plugin.Stop();
        }
    }

    [Fact]
    public async Task Reuses_last_chosen_directories_after_the_plugin_restarts()
    {
        using var ws = new TestWorkspace();
        (string source, string output) = MakePluginDirectories(ws);
        ws.MakeFile(Path.Combine(source, "a.jpg"), "a", MediaFixtures.Midday2024May1);
        var context = new TestToolContext(Path.Combine(ws.Root, "user-data"));

        var first = new OrganizerController(context);
        try
        {
            ChooseViaDialog(first, "source", source);
            ChooseViaDialog(first, "output", output);
        }
        finally
        {
            first.Stop();
        }

        // 模拟插件重启：新的控制器实例，只共享持久化设置
        var second = new OrganizerController(context);
        try
        {
            OrganizerState state = second.GetState();
            Assert.Equal(MoveAccess.NormalizeDirectory(source), state.LastSourceDir);
            Assert.Equal(MoveAccess.NormalizeDirectory(output), state.LastOutputDir);

            OrganizerPlan plan = await Task.Run(() => second.Scan(source, output));
            Assert.Single(plan.Items);
        }
        finally
        {
            second.Stop();
        }
    }

    [Fact]
    public async Task Rejects_invalid_directory_parameters_and_invalid_directory_kind()
    {
        using var ws = new TestWorkspace();
        (string source, string output) = MakePluginDirectories(ws);
        var plugin = new OrganizerController(new TestToolContext(Path.Combine(ws.Root, "user-data")));
        try
        {
            Assert.Contains("文件夹类型无效", Assert.Throws<OrganizerException>(() => plugin.RegisterChosenDirectory("other", source)).Message);
            Assert.Null(plugin.RegisterChosenDirectory("source", null));
            Assert.Null(plugin.RegisterChosenDirectory("source", ""));

            ChooseViaDialog(plugin, "source", source);
            ChooseViaDialog(plugin, "output", output);

            Assert.Contains("文件夹参数无效", Assert.Throws<OrganizerException>(() => plugin.Scan("", output)).Message);
            Assert.Contains("文件夹参数无效", Assert.Throws<OrganizerException>(() => plugin.Scan(source, "   ")).Message);

            OrganizerPlan plan = await Task.Run(() => plugin.Scan(source, output));
            Assert.Empty(plan.Items);

            Assert.Contains("预览已失效，请重新扫描", Assert.Throws<OrganizerException>(() => plugin.Execute("", source, output)).Message);
            Assert.Contains("预览已失效，请重新扫描", Assert.Throws<OrganizerException>(() => plugin.Execute("   ", source, output)).Message);

            // 参数错误不会消耗有效凭证
            var ok = new OrganizerController(new TestToolContext(Path.Combine(ws.Root, "user-data-2")));
            ok.RegisterChosenDirectory("source", source);
            ok.RegisterChosenDirectory("output", output);
            OrganizerPlan secondPlan = await Task.Run(() => ok.Scan(source, output));
            Assert.False(string.IsNullOrEmpty(secondPlan.PreviewId));
        }
        finally
        {
            plugin.Stop();
        }
    }

    [Fact]
    public async Task Scan_with_no_media_returns_empty_plan_and_clears_previous_preview()
    {
        using var ws = new TestWorkspace();
        (string source, string output) = MakePluginDirectories(ws);
        string a = Path.Combine(source, "a.jpg");
        ws.MakeFile(a, "a", MediaFixtures.Midday2024May1);
        var plugin = new OrganizerController(new TestToolContext(Path.Combine(ws.Root, "user-data")));
        try
        {
            ChooseViaDialog(plugin, "source", source);
            ChooseViaDialog(plugin, "output", output);
            OrganizerPlan first = await Task.Run(() => plugin.Scan(source, output));
            Assert.Single(first.Items);

            File.Delete(a);
            OrganizerPlan second = await Task.Run(() => plugin.Scan(source, output));
            Assert.Empty(second.Items);

            OrganizerException stale = await Assert.ThrowsAsync<OrganizerException>(
                () => Task.Run(() => plugin.Execute(first.PreviewId, source, output)));
            Assert.Contains("预览已失效，请重新扫描", stale.Message);
        }
        finally
        {
            plugin.Stop();
        }
    }

    // ------------------------------------------------------------------ 辅助

    private static (string Source, string Output) MakePluginDirectories(TestWorkspace ws)
    {
        string source = ws.Dir("src");
        string output = ws.Dir("out");
        ws.Dir("user-data");
        return (source, output);
    }

    private static string? ChooseViaDialog(OrganizerController plugin, string kind, string? dir) =>
        plugin.RegisterChosenDirectory(kind, dir);

    private static string[] ListDirectory(string dir) =>
        Directory.Exists(dir)
            ? Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).OfType<string>().OrderBy(name => name, StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();
}
