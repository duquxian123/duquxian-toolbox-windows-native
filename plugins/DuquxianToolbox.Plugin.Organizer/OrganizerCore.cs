using System.ComponentModel;
using System.Globalization;
using System.IO;

namespace DuquxianToolbox.Plugin.Organizer;

/// <summary>
/// 媒体整理的核心逻辑（对应 Electron 版 main/core.ts）：
/// 扫描文件夹 → 判断拍摄时间 → 生成按年份 / 日期重命名的计划 → 依据一次性快照执行移动。
/// </summary>
public static class OrganizerCore
{
    public const string ContentChangedMessage = "源文件夹内容已发生变化，请重新扫描预览后再整理";

    private const int ErrorNotSameDevice = 17; // Win32 ERROR_NOT_SAME_DEVICE，Node 中对应 EXDEV

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.Ordinal)
    {
        ".jpg",
        ".jpeg",
        ".png",
        ".heic",
        ".heif",
        ".webp",
        ".gif",
        ".bmp",
        ".tif",
        ".tiff",
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.Ordinal)
    {
        ".mp4",
        ".mov",
        ".m4v",
        ".avi",
        ".mkv",
        ".mts",
        ".m2ts",
        ".3gp",
        ".wmv",
    };

    // ------------------------------------------------------------------ 基础工具

    /// <summary>与 Node 的 path.extname 行为一致：以点开头的文件名没有扩展名。</summary>
    public static string GetExtension(string path)
    {
        string name = Path.GetFileName(path);
        int dot = name.LastIndexOf('.');
        return dot <= 0 ? "" : name[dot..];
    }

    public static bool IsImageFile(string fileName) => ImageExtensions.Contains(GetExtension(fileName).ToLowerInvariant());

    public static bool IsVideoFile(string fileName) => VideoExtensions.Contains(GetExtension(fileName).ToLowerInvariant());

    public static bool IsMediaFile(string fileName)
    {
        string extension = GetExtension(fileName).ToLowerInvariant();
        return ImageExtensions.Contains(extension) || VideoExtensions.Contains(extension);
    }

    public static string FormatDateName(DateTime date) =>
        string.Create(CultureInfo.InvariantCulture, $"{date.Year:D4}-{date.Month:D2}-{date.Day:D2}");

    public static string FormatDateName(DateTimeOffset date) => FormatDateName(date.DateTime);

    private static void AssertValidDirectories(string sourceDir, string outputDir)
    {
        string source = MoveAccess.NormalizeDirectory(sourceDir);
        string output = MoveAccess.NormalizeDirectory(outputDir);
        bool windows = OperatingSystem.IsWindows();
        string comparableSource = windows ? source.ToLowerInvariant() : source;
        string comparableOutput = windows ? output.ToLowerInvariant() : output;

        if (comparableSource == comparableOutput)
        {
            throw new OrganizerException("源文件夹和输出文件夹不能是同一个");
        }

        // 与 Electron 版保持一致：直接拼上路径分隔符后再比较前缀（所以不会把单个文件夹误判为父子关系）。
        if (comparableOutput.StartsWith(comparableSource + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new OrganizerException("输出文件夹不能位于源文件夹内部");
        }
    }

    /// <summary>列出目录下已有的名字（小写）；目录不存在或被普通文件占用时按“无已占用名字”处理。</summary>
    private static HashSet<string> ListExistingNames(string directory)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                names.Add(Path.GetFileName(entry).ToLowerInvariant());
            }
        }
        catch (DirectoryNotFoundException)
        {
            // ENOENT
        }
        catch (IOException) when (!Directory.Exists(directory))
        {
            // ENOTDIR：年份路径被普通文件占用，执行阶段 mkdir 时会按单文件失败收集
        }

        return names;
    }

    /// <summary>为同一天的目标名分配不冲突的文件名（-2、-3 递增）。</summary>
    public static string AllocateTargetName(string dateName, string extension, HashSet<string> taken)
    {
        string normalizedExtension = extension.ToLowerInvariant();
        string candidate = dateName + normalizedExtension;
        int suffix = 2;
        while (taken.Contains(candidate.ToLowerInvariant()))
        {
            candidate = $"{dateName}-{suffix}{normalizedExtension}";
            suffix += 1;
        }

        taken.Add(candidate.ToLowerInvariant());
        return candidate;
    }

    private static DateTimeOffset TruncateToMilliseconds(DateTimeOffset value) =>
        DateTimeOffset.FromUnixTimeMilliseconds(value.ToUnixTimeMilliseconds());

    // ------------------------------------------------------------------ 扫描与计划

    /// <summary>扫描源文件夹并生成带文件身份信息（大小、修改时间）的计划快照。</summary>
    public static OrganizerPlanSnapshot BuildPlanSnapshot(
        string sourceDir,
        string outputDir,
        IProgress<OrganizerProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        AssertValidDirectories(sourceDir, outputDir);
        string source = MoveAccess.NormalizeDirectory(sourceDir);
        string output = MoveAccess.NormalizeDirectory(outputDir);

        var entries = new DirectoryInfo(source).EnumerateFileSystemInfos().ToList();

        var mediaFiles = new List<string>();
        int skippedNonMedia = 0;
        foreach (FileSystemInfo entry in entries)
        {
            if (entry.Name.StartsWith('.'))
            {
                continue;
            }

            // 与 Dirent.isFile() 对齐：目录与符号链接都不参与
            if (entry is not FileInfo || entry.LinkTarget is not null)
            {
                continue;
            }

            if (IsMediaFile(entry.Name))
            {
                mediaFiles.Add(entry.Name);
            }
            else
            {
                skippedNonMedia += 1;
            }
        }

        // 每个年份文件夹的已占用名字：磁盘上已有的 + 本计划已分配的
        var takenByYear = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var items = new List<OrganizerPlanSnapshotItem>(mediaFiles.Count);

        for (int index = 0; index < mediaFiles.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string fileName = mediaFiles[index];
            progress?.Report(new OrganizerProgress(index, mediaFiles.Count, fileName));

            string sourcePath = Path.Combine(source, fileName);
            var info = new FileInfo(sourcePath);
            if (!info.Exists)
            {
                throw new OrganizerException(ContentChangedMessage);
            }

            long size = info.Length;
            long mtimeTicks = info.LastWriteTimeUtc.Ticks;
            var mtime = new DateTimeOffset(mtimeTicks, TimeSpan.Zero);

            CaptureTimeResult capture = MediaMetadata.ResolveTakenTime(sourcePath, mtime);
            DateTimeOffset takenAt = TruncateToMilliseconds(capture.TakenAt);
            DateTimeOffset localTime = takenAt.ToLocalTime();
            string year = localTime.Year.ToString(CultureInfo.InvariantCulture);

            if (!takenByYear.TryGetValue(year, out HashSet<string>? taken))
            {
                taken = ListExistingNames(Path.Combine(output, year));
                takenByYear[year] = taken;
            }

            string targetName = AllocateTargetName(FormatDateName(localTime), GetExtension(fileName), taken);
            items.Add(new OrganizerPlanSnapshotItem
            {
                FileName = fileName,
                SourcePath = sourcePath,
                TakenAt = takenAt,
                TimeSource = capture.Captured ? OrganizerTimeSource.Captured : OrganizerTimeSource.File,
                Year = year,
                TargetName = targetName,
                TargetPath = Path.Combine(output, year, targetName),
                Size = size,
                MTimeTicks = mtimeTicks,
            });
        }

        progress?.Report(new OrganizerProgress(mediaFiles.Count, mediaFiles.Count, null));

        var sorted = items
            .OrderBy(item => item.TakenAt)
            .ThenBy(item => item.FileName, StringComparer.InvariantCulture)
            .ToList();

        return new OrganizerPlanSnapshot
        {
            SourceDir = source,
            OutputDir = output,
            Items = sorted,
            SkippedNonMedia = skippedNonMedia,
        };
    }

    /// <summary>生成不含内部身份信息的计划（PreviewId 为空，由调用方分配）。</summary>
    public static OrganizerPlan BuildPlan(
        string sourceDir,
        string outputDir,
        IProgress<OrganizerProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        OrganizerPlanSnapshot snapshot = BuildPlanSnapshot(sourceDir, outputDir, progress, cancellationToken);
        return new OrganizerPlan
        {
            SourceDir = snapshot.SourceDir,
            OutputDir = snapshot.OutputDir,
            Items = snapshot.Items.Select(item => item.ToPlanItem()).ToList(),
            SkippedNonMedia = snapshot.SkippedNonMedia,
        };
    }

    // ------------------------------------------------------------------ 移动文件

    private static bool IsCrossDeviceError(Exception exception)
    {
        if (exception is IOException io && io.HResult == unchecked((int)0x80070000 | ErrorNotSameDevice))
        {
            return true;
        }

        if (exception is Win32Exception win32 && win32.NativeErrorCode == ErrorNotSameDevice)
        {
            return true;
        }

        if (exception.InnerException is { } inner)
        {
            return IsCrossDeviceError(inner);
        }

        return false;
    }

    /// <summary>
    /// 移动单个文件；跨磁盘（rename 返回 EXDEV 等价错误）时退回到“复制临时文件 → 校验大小 → 改名 → 删除源文件”。
    /// <paramref name="rename"/> 仅用于测试注入；生产路径直接调用 <see cref="File.Move(string, string)"/>。
    /// </summary>
    internal static void MoveFile(string sourcePath, string targetPath, Action<string, string>? rename = null)
    {
        rename ??= static (from, to) => File.Move(from, to);
        try
        {
            rename(sourcePath, targetPath);
        }
        catch (Exception exception) when (IsCrossDeviceError(exception))
        {
            MoveFileAcrossVolumes(sourcePath, targetPath, rename);
        }
    }

    private static void MoveFileAcrossVolumes(string sourcePath, string targetPath, Action<string, string> rename)
    {
        string temporaryPath =
            $"{targetPath}.partial-{Environment.ProcessId}-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Random.Shared.NextInt64():x}";
        try
        {
            File.Copy(sourcePath, temporaryPath, overwrite: false);
            long sourceSize = new FileInfo(sourcePath).Length;
            long targetSize = new FileInfo(temporaryPath).Length;
            if (sourceSize != targetSize)
            {
                throw new IOException("跨磁盘复制后的文件大小不一致");
            }

            rename(temporaryPath, targetPath);
            try
            {
                File.Delete(sourcePath);
            }
            catch (Exception unlinkError)
            {
                try
                {
                    File.Delete(targetPath);
                }
                catch (Exception cleanupError)
                {
                    throw new IOException($"源文件删除失败，且副本清理失败：{cleanupError.Message}", unlinkError);
                }

                throw;
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch
            {
                // 清理临时文件失败不覆盖主流程的结果
            }
        }
    }

    private static string ErrorMessage(Exception exception) =>
        string.IsNullOrEmpty(exception.Message) ? exception.GetType().Name : exception.Message;

    private static OrganizerExecuteResult MovePlanItems(
        string outputDir,
        IReadOnlyList<OrganizerPlanSnapshotItem> items,
        int skippedNonMedia,
        IProgress<OrganizerProgress>? progress = null)
    {
        var failed = new List<OrganizerFailure>();
        int moved = 0;
        for (int index = 0; index < items.Count; index++)
        {
            OrganizerPlanSnapshotItem item = items[index];
            try
            {
                Directory.CreateDirectory(Path.Combine(outputDir, item.Year));
                MoveFile(item.SourcePath, item.TargetPath);
                moved += 1;
            }
            catch (Exception exception)
            {
                failed.Add(new OrganizerFailure(item.FileName, ErrorMessage(exception)));
            }

            progress?.Report(new OrganizerProgress(index + 1, items.Count, item.FileName));
        }

        return new OrganizerExecuteResult
        {
            Moved = moved,
            Failed = failed,
            SkippedNonMedia = skippedNonMedia,
        };
    }

    /// <summary>重新生成计划后立即移动（不经过预览凭证，供测试与内部使用）。</summary>
    public static OrganizerExecuteResult ExecutePlan(
        string sourceDir,
        string outputDir,
        IProgress<OrganizerProgress>? progress = null)
    {
        OrganizerPlanSnapshot snapshot = BuildPlanSnapshot(sourceDir, outputDir);
        return MovePlanItems(snapshot.OutputDir, snapshot.Items, snapshot.SkippedNonMedia, progress);
    }

    // ------------------------------------------------------------------ 快照校验与执行

    private static bool SameDirectory(string first, string second)
    {
        string a = MoveAccess.NormalizeDirectory(first);
        string b = MoveAccess.NormalizeDirectory(second);
        if (OperatingSystem.IsWindows())
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(a, b, StringComparison.Ordinal);
    }

    private static bool IsMissingPathError(Exception exception)
    {
        if (exception is DirectoryNotFoundException or FileNotFoundException)
        {
            return true;
        }

        if (exception is IOException io)
        {
            // ERROR_FILE_NOT_FOUND(2) / ERROR_PATH_NOT_FOUND(3) / ERROR_DIRECTORY(267)：对应 ENOENT / ENOTDIR
            int low = io.HResult & 0xFFFF;
            if (low is 2 or 3 or 267)
            {
                return true;
            }

            if (io.InnerException is Win32Exception win32 && win32.NativeErrorCode is 2 or 3 or 267)
            {
                return true;
            }
        }

        return false;
    }

    private static void AssertSnapshotMatches(OrganizerPlanSnapshot snapshot, OrganizerPlanSnapshot current)
    {
        if (!SameDirectory(snapshot.SourceDir, current.SourceDir) ||
            !SameDirectory(snapshot.OutputDir, current.OutputDir) ||
            snapshot.Items.Count != current.Items.Count ||
            snapshot.SkippedNonMedia != current.SkippedNonMedia)
        {
            throw new OrganizerException(ContentChangedMessage);
        }

        for (int index = 0; index < snapshot.Items.Count; index++)
        {
            OrganizerPlanSnapshotItem expected = snapshot.Items[index];
            OrganizerPlanSnapshotItem actual = current.Items[index];
            if (!string.Equals(expected.FileName, actual.FileName, StringComparison.Ordinal) ||
                !string.Equals(expected.SourcePath, actual.SourcePath, StringComparison.Ordinal) ||
                !string.Equals(expected.TargetPath, actual.TargetPath, StringComparison.Ordinal) ||
                !string.Equals(expected.TargetName, actual.TargetName, StringComparison.Ordinal) ||
                expected.TakenAt != actual.TakenAt ||
                expected.TimeSource != actual.TimeSource ||
                !string.Equals(expected.Year, actual.Year, StringComparison.Ordinal) ||
                expected.Size != actual.Size ||
                expected.MTimeTicks != actual.MTimeTicks)
            {
                throw new OrganizerException(ContentChangedMessage);
            }
        }
    }

    private static void AssertSourceFilesUnchanged(OrganizerPlanSnapshot snapshot)
    {
        foreach (OrganizerPlanSnapshotItem item in snapshot.Items)
        {
            try
            {
                var info = new FileInfo(item.SourcePath);
                if (!info.Exists ||
                    (info.Attributes & FileAttributes.Directory) != 0 ||
                    info.Length != item.Size ||
                    info.LastWriteTimeUtc.Ticks != item.MTimeTicks)
                {
                    throw new OrganizerException(ContentChangedMessage);
                }
            }
            catch (OrganizerException)
            {
                throw;
            }
            catch
            {
                throw new OrganizerException(ContentChangedMessage);
            }
        }
    }

    /// <summary>按预览快照执行：只有当前目录内容与快照完全一致时才移动，且只移动快照中的文件。</summary>
    public static OrganizerExecuteResult ExecuteSnapshot(
        OrganizerPlanSnapshot snapshot,
        string sourceDir,
        string outputDir,
        IProgress<OrganizerProgress>? progress = null)
    {
        if (!SameDirectory(sourceDir, snapshot.SourceDir) ||
            !SameDirectory(outputDir, snapshot.OutputDir))
        {
            throw new OrganizerException(ContentChangedMessage);
        }

        OrganizerPlanSnapshot current;
        try
        {
            current = BuildPlanSnapshot(snapshot.SourceDir, snapshot.OutputDir);
        }
        catch (Exception exception) when (IsMissingPathError(exception))
        {
            throw new OrganizerException(ContentChangedMessage, exception);
        }

        AssertSnapshotMatches(snapshot, current);
        AssertSourceFilesUnchanged(snapshot);
        return MovePlanItems(snapshot.OutputDir, snapshot.Items, snapshot.SkippedNonMedia, progress);
    }
}
