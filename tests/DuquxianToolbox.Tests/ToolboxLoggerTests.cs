using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DuquxianToolbox.App.Services;
using DuquxianToolbox.Core;

namespace DuquxianToolbox.Tests;

public class ToolboxLoggerTests
{
    private const string TruncationSuffix = "…[truncated]";

    [Fact]
    public void Log_DefaultScope_WritesOneValidJsonLinePerEntryWithExpectedFields()
    {
        using var workspace = new TempWorkspace();
        var logDirectory = Path.Combine(workspace.Root, "logs");
        var now = new DateTimeOffset(2026, 12, 26, 16, 20, 0, TimeSpan.FromHours(8));
        var logger = new ToolboxLogger(logDirectory, () => now);

        logger.Info("你好，世界", new { Name = "中文值", Count = 3, Nested = new { Ok = true } });
        logger.Warn("普通警告");

        Exception thrown;
        try
        {
            throw new InvalidOperationException("出错了");
        }
        catch (Exception ex)
        {
            thrown = ex;
        }

        logger.Error("操作失败", thrown, new { Step = 2 });

        var path = logger.CurrentLogFilePath;
        Assert.Equal(Path.Combine(logDirectory, "toolbox-2026-12-26.log"), path);
        Assert.True(File.Exists(path));

        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

        var raw = new UTF8Encoding(false).GetString(bytes);
        Assert.Contains("你好，世界", raw);
        Assert.Contains("中文值", raw);
        Assert.DoesNotContain("\\u4f60", raw);

        var lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);

        using var infoDoc = JsonDocument.Parse(lines[0]);
        var info = infoDoc.RootElement;
        Assert.Equal("2026-12-26T16:20:00.000+08:00", info.GetProperty("time").GetString());
        Assert.Equal("info", info.GetProperty("level").GetString());
        Assert.Equal("app", info.GetProperty("scope").GetString());
        Assert.Equal("你好，世界", info.GetProperty("message").GetString());
        var data = info.GetProperty("data");
        Assert.Equal("中文值", data.GetProperty("Name").GetString());
        Assert.Equal(3, data.GetProperty("Count").GetInt32());
        Assert.True(data.GetProperty("Nested").GetProperty("Ok").GetBoolean());
        Assert.False(info.TryGetProperty("error", out _));

        using var warnDoc = JsonDocument.Parse(lines[1]);
        var warn = warnDoc.RootElement;
        Assert.Equal("warn", warn.GetProperty("level").GetString());
        Assert.Equal("普通警告", warn.GetProperty("message").GetString());
        Assert.False(warn.TryGetProperty("data", out _));
        Assert.False(warn.TryGetProperty("error", out _));

        using var errorDoc = JsonDocument.Parse(lines[2]);
        var errorLine = errorDoc.RootElement;
        Assert.Equal("error", errorLine.GetProperty("level").GetString());
        Assert.Equal(2, errorLine.GetProperty("data").GetProperty("Step").GetInt32());
        var error = errorLine.GetProperty("error");
        Assert.Contains("InvalidOperationException", error.GetProperty("type").GetString());
        Assert.Equal("出错了", error.GetProperty("message").GetString());
        Assert.False(string.IsNullOrEmpty(error.GetProperty("stack").GetString()));
    }

    [Fact]
    public void Log_StringData_IsWrittenAsReadableJsonString()
    {
        using var workspace = new TempWorkspace();
        var logDirectory = Path.Combine(workspace.Root, "logs");
        var now = new DateTimeOffset(2026, 12, 26, 16, 20, 0, TimeSpan.FromHours(8));
        var logger = new ToolboxLogger(logDirectory, () => now);

        logger.Info("文本数据", "中文文本");

        var lines = File.ReadAllLines(logger.CurrentLogFilePath);
        var line = Assert.Single(lines);
        Assert.Contains("中文文本", line);

        using var doc = JsonDocument.Parse(line);
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal(JsonValueKind.String, data.ValueKind);
        Assert.Equal("中文文本", data.GetString());
    }

    [Fact]
    public void ForScope_SharesTheSameFileAndRecordsItsOwnScope()
    {
        using var workspace = new TempWorkspace();
        var logDirectory = Path.Combine(workspace.Root, "logs");
        var now = new DateTimeOffset(2026, 12, 26, 16, 20, 0, TimeSpan.FromHours(8));
        var logger = new ToolboxLogger(logDirectory, () => now);

        var scoped = logger.ForScope("organizer");
        scoped.Log(ToolLogLevel.Warning, "来自工具");
        logger.Info("来自主程序");

        var files = logger.GetLogFiles();
        var file = Assert.Single(files);
        Assert.Equal(logger.CurrentLogFilePath, file);

        var lines = File.ReadAllLines(file);
        Assert.Equal(2, lines.Length);

        using var first = JsonDocument.Parse(lines[0]);
        Assert.Equal("organizer", first.RootElement.GetProperty("scope").GetString());
        Assert.Equal("warn", first.RootElement.GetProperty("level").GetString());
        Assert.Equal("来自工具", first.RootElement.GetProperty("message").GetString());

        using var second = JsonDocument.Parse(lines[1]);
        Assert.Equal("app", second.RootElement.GetProperty("scope").GetString());
        Assert.Equal("info", second.RootElement.GetProperty("level").GetString());
        Assert.Equal("来自主程序", second.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public void Log_WhenDateChanges_AppendsSameDayAndCreatesNewDailyFile()
    {
        using var workspace = new TempWorkspace();
        var logDirectory = Path.Combine(workspace.Root, "logs");
        var current = new DateTimeOffset(2026, 12, 26, 9, 0, 0, TimeSpan.FromHours(8));
        var logger = new ToolboxLogger(logDirectory, () => current);

        logger.Info("第一天一");
        logger.Info("第一天二");

        var firstFile = Path.Combine(logDirectory, "toolbox-2026-12-26.log");
        Assert.Equal(firstFile, logger.CurrentLogFilePath);
        Assert.Equal(2, File.ReadAllLines(firstFile).Length);

        current = new DateTimeOffset(2026, 12, 27, 0, 0, 1, TimeSpan.FromHours(8));
        logger.Info("第二天一");

        var secondFile = Path.Combine(logDirectory, "toolbox-2026-12-27.log");
        Assert.Equal(secondFile, logger.CurrentLogFilePath);
        Assert.Equal(2, File.ReadAllLines(firstFile).Length);
        Assert.Single(File.ReadAllLines(secondFile));

        var files = logger.GetLogFiles();
        Assert.Equal(new[] { firstFile, secondFile }, files.ToArray());
    }

    [Fact]
    public void Retention_DeletesFilesOlderThanFourteenDays_KeepsBoundaryAndNonLogFiles()
    {
        using var workspace = new TempWorkspace();
        var logDirectory = Path.Combine(workspace.Root, "logs");
        Directory.CreateDirectory(logDirectory);

        var tooOld = WriteFile(logDirectory, "toolbox-2026-01-01.log", "old");
        var boundary = WriteFile(logDirectory, "toolbox-2026-01-02.log", "boundary-keep");
        var recent = WriteFile(logDirectory, "toolbox-2026-01-14.log", "recent");
        var notes = WriteFile(logDirectory, "notes.txt", "keep me");
        var unrelatedLog = WriteFile(logDirectory, "other-2026-01-01.log", "keep me too");
        var unparsable = WriteFile(logDirectory, "toolbox-not-a-date.log", "keep");

        var now = new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.FromHours(8));
        var logger = new ToolboxLogger(logDirectory, () => now);
        logger.Info("今天");

        Assert.False(File.Exists(tooOld));
        Assert.True(File.Exists(boundary));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(notes));
        Assert.True(File.Exists(unrelatedLog));
        Assert.True(File.Exists(unparsable));
        Assert.True(File.Exists(Path.Combine(logDirectory, "toolbox-2026-01-15.log")));
    }

    [Fact]
    public void Retention_AlsoRunsWhenWritingOnALaterDay()
    {
        using var workspace = new TempWorkspace();
        var logDirectory = Path.Combine(workspace.Root, "logs");
        Directory.CreateDirectory(logDirectory);

        var fallingOut = WriteFile(logDirectory, "toolbox-2026-01-02.log", "will fall out");
        var stillKept = WriteFile(logDirectory, "toolbox-2026-01-03.log", "kept");

        var current = new DateTimeOffset(2026, 1, 15, 23, 0, 0, TimeSpan.FromHours(8));
        var logger = new ToolboxLogger(logDirectory, () => current);
        Assert.True(File.Exists(fallingOut));

        current = new DateTimeOffset(2026, 1, 16, 0, 1, 0, TimeSpan.FromHours(8));
        logger.Info("跨天写入");

        Assert.False(File.Exists(fallingOut));
        Assert.True(File.Exists(stillKept));
        Assert.True(File.Exists(Path.Combine(logDirectory, "toolbox-2026-01-16.log")));
    }

    [Fact]
    public void GetLogFiles_And_GetTotalSizeBytes_ReportOnlyLogFilesInOrder()
    {
        using var workspace = new TempWorkspace();
        var logDirectory = Path.Combine(workspace.Root, "logs");
        var current = new DateTimeOffset(2026, 12, 26, 9, 0, 0, TimeSpan.FromHours(8));
        var logger = new ToolboxLogger(logDirectory, () => current);

        Assert.Empty(logger.GetLogFiles());
        Assert.Equal(0L, logger.GetTotalSizeBytes());

        logger.Info("第一天");
        current = current.AddDays(1);
        logger.Info("第二天");

        var notes = Path.Combine(logDirectory, "notes.txt");
        File.WriteAllText(notes, "not a log file");

        var files = logger.GetLogFiles();
        Assert.Equal(2, files.Count);
        var expected = files.OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, files.ToArray());
        Assert.DoesNotContain(files, f => f.EndsWith("notes.txt", StringComparison.OrdinalIgnoreCase));

        var expectedTotal = files.Sum(f => new FileInfo(f).Length);
        Assert.Equal(expectedTotal, logger.GetTotalSizeBytes());
        Assert.True(logger.GetTotalSizeBytes() > 0);
    }

    [Fact]
    public void ExportBundle_CreatesZipContainingAllLogFiles()
    {
        using var workspace = new TempWorkspace();
        var logDirectory = Path.Combine(workspace.Root, "logs");
        var current = new DateTimeOffset(2026, 12, 26, 8, 0, 0, TimeSpan.FromHours(8));
        var logger = new ToolboxLogger(logDirectory, () => current);
        logger.Info("第一天的日志");
        current = current.AddDays(1);
        logger.Info("第二天的日志");

        var destination = Path.Combine(workspace.Root, "exports", "nested", "logs.zip");
        var result = logger.ExportBundle(destination);

        Assert.Equal(destination, result);
        Assert.True(File.Exists(destination));

        using var zipStream = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);

        var entryNames = archive.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "toolbox-2026-12-26.log", "toolbox-2026-12-27.log" }, entryNames);

        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            var content = reader.ReadToEnd();
            Assert.Equal(File.ReadAllText(Path.Combine(logDirectory, entry.FullName)), content);
            Assert.NotEmpty(content);
        }
    }

    [Fact]
    public void ExportBundle_WhenNoLogsExist_RecreatesDirectoryAndCreatesEmptyZip()
    {
        using var workspace = new TempWorkspace();
        var logDirectory = Path.Combine(workspace.Root, "logs");
        var now = new DateTimeOffset(2026, 12, 26, 8, 0, 0, TimeSpan.FromHours(8));
        var logger = new ToolboxLogger(logDirectory, () => now);

        Directory.Delete(logDirectory, recursive: false);
        Assert.False(Directory.Exists(logDirectory));

        var destination = Path.Combine(workspace.Root, "empty.zip");
        var result = logger.ExportBundle(destination);

        Assert.Equal(destination, result);
        Assert.True(Directory.Exists(logDirectory));
        Assert.True(File.Exists(destination));

        using var zipStream = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);
        Assert.Empty(archive.Entries);
    }

    [Fact]
    public void WhenLogDirectoryIsAnExistingFile_ConstructingAndLoggingDoNotThrow()
    {
        using var workspace = new TempWorkspace();
        var blockedPath = Path.Combine(workspace.Root, "not-a-directory");
        File.WriteAllText(blockedPath, "i am a file");
        var now = new DateTimeOffset(2026, 12, 26, 8, 0, 0, TimeSpan.FromHours(8));

        ToolboxLogger logger = null!;
        var constructException = Record.Exception(() =>
        {
            logger = new ToolboxLogger(blockedPath, () => now);
            logger.Info("第一次写入");
            logger.Warn("第二次写入");
            logger.Error("第三次写入", new InvalidOperationException("boom"));
            logger.ForScope("scope").Info("作用域写入");
        });

        Assert.Null(constructException);
        Assert.Equal(blockedPath, logger.LogDirectory);
        Assert.Equal(Path.Combine(blockedPath, "toolbox-2026-12-26.log"), logger.CurrentLogFilePath);
        Assert.Empty(logger.GetLogFiles());
        Assert.Equal(0L, logger.GetTotalSizeBytes());
        Assert.True(File.Exists(blockedPath));
        Assert.Equal("i am a file", File.ReadAllText(blockedPath));
    }

    [Fact]
    public void Log_TruncatesOverlongMessageDataAndStack()
    {
        using var workspace = new TempWorkspace();
        var logDirectory = Path.Combine(workspace.Root, "logs");
        var now = new DateTimeOffset(2026, 12, 26, 8, 0, 0, TimeSpan.FromHours(8));
        var logger = new ToolboxLogger(logDirectory, () => now);

        logger.Log(ToolLogLevel.Error, new string('m', 5000), new { Payload = new string('d', 13000) }, new LongStackException());

        var line = Assert.Single(File.ReadAllLines(logger.CurrentLogFilePath));
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;

        var message = root.GetProperty("message").GetString()!;
        Assert.EndsWith(TruncationSuffix, message);
        Assert.Equal(4000 + TruncationSuffix.Length, message.Length);
        Assert.StartsWith(new string('m', 100), message);

        var data = root.GetProperty("data");
        Assert.Equal(JsonValueKind.String, data.ValueKind);
        var dataText = data.GetString()!;
        Assert.EndsWith(TruncationSuffix, dataText);
        Assert.Equal(12000 + TruncationSuffix.Length, dataText.Length);

        var stack = root.GetProperty("error").GetProperty("stack").GetString()!;
        Assert.EndsWith(TruncationSuffix, stack);
        Assert.Equal(8000 + TruncationSuffix.Length, stack.Length);
    }

    [Fact]
    public void Log_WhenDataCannotBeSerialized_FallsBackToText()
    {
        using var workspace = new TempWorkspace();
        var logDirectory = Path.Combine(workspace.Root, "logs");
        var now = new DateTimeOffset(2026, 12, 26, 8, 0, 0, TimeSpan.FromHours(8));
        var logger = new ToolboxLogger(logDirectory, () => now);

        logger.Info("序列化失败", new ThrowingPayload());

        var line = Assert.Single(File.ReadAllLines(logger.CurrentLogFilePath));
        using var doc = JsonDocument.Parse(line);
        Assert.Equal("降级文本", doc.RootElement.GetProperty("data").GetString());
    }

    [Fact]
    public async Task Log_FromMultipleThreads_WritesCompleteValidJsonLines()
    {
        using var workspace = new TempWorkspace();
        var logDirectory = Path.Combine(workspace.Root, "logs");
        var now = new DateTimeOffset(2026, 12, 26, 8, 0, 0, TimeSpan.FromHours(8));
        var logger = new ToolboxLogger(logDirectory, () => now);

        var tasks = Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            var scoped = logger.ForScope($"worker-{worker}");
            for (var i = 0; i < 25; i++)
            {
                scoped.Info($"消息 {worker}-{i}", new { Worker = worker, Index = i });
            }
        })).ToArray();

        await Task.WhenAll(tasks);

        var lines = File.ReadAllLines(logger.CurrentLogFilePath);
        Assert.Equal(200, lines.Length);
        foreach (var line in lines)
        {
            using var doc = JsonDocument.Parse(line);
            Assert.StartsWith("worker-", doc.RootElement.GetProperty("scope").GetString());
            Assert.Equal("info", doc.RootElement.GetProperty("level").GetString());
        }
    }

    private static string WriteFile(string directory, string fileName, string content)
    {
        var path = Path.Combine(directory, fileName);
        File.WriteAllText(path, content);
        return path;
    }

    private sealed class TempWorkspace : IDisposable
    {
        public TempWorkspace()
        {
            Root = Path.Combine(Path.GetTempPath(), "DuquxianToolbox.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch
            {
                // 清理失败不影响测试结果
            }
        }
    }

    private sealed class LongStackException : Exception
    {
        public override string? StackTrace => new string('s', 9000);
    }

    private sealed class ThrowingPayload
    {
        public string Broken => throw new InvalidOperationException("无法序列化");

        public override string ToString() => "降级文本";
    }
}
