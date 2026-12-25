using System.Globalization;

namespace DuquxianToolbox.Plugin.Organizer;

/// <summary>时间来源：拍摄时间（EXIF / mvhd）或文件修改时间。</summary>
public enum OrganizerTimeSource
{
    Captured,
    File,
}

/// <summary>文件夹选择类型（与 Electron 版 IPC 的 kind 字符串一致）。</summary>
public enum OrganizerDirectoryKind
{
    Source,
    Output,
}

/// <summary>面向界面的计划条目（不含文件大小、修改时间等内部身份信息）。</summary>
public sealed class OrganizerPlanItem
{
    /// <summary>原文件名（含扩展名）。</summary>
    public required string FileName { get; init; }

    /// <summary>源文件完整路径。</summary>
    public required string SourcePath { get; init; }

    /// <summary>用于分类的时间（UTC 时刻，毫秒精度）。</summary>
    public required DateTimeOffset TakenAt { get; init; }

    /// <summary>时间来源：拍摄时间 / 文件修改时间。</summary>
    public required OrganizerTimeSource TimeSource { get; init; }

    /// <summary>年份文件夹名，如 "2024"。</summary>
    public required string Year { get; init; }

    /// <summary>目标文件名（含扩展名），如 "2024-05-01.jpg"。</summary>
    public required string TargetName { get; init; }

    /// <summary>目标文件完整路径。</summary>
    public required string TargetPath { get; init; }

    /// <summary>与 Electron 版 <c>toISOString()</c> 相同格式的 UTC 时间字符串。</summary>
    public string TakenAtIso => TakenAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}

/// <summary>预览计划：界面展示用，附带一次性预览凭证。</summary>
public sealed class OrganizerPlan
{
    /// <summary>单次预览凭证，执行时需要回传。</summary>
    public string PreviewId { get; init; } = "";

    public required string SourceDir { get; init; }

    public required string OutputDir { get; init; }

    public required IReadOnlyList<OrganizerPlanItem> Items { get; init; }

    /// <summary>跳过的非媒体文件数量。</summary>
    public required int SkippedNonMedia { get; init; }
}

/// <summary>单个文件移动失败的信息。</summary>
public sealed record OrganizerFailure(string FileName, string Error);

/// <summary>执行结果。</summary>
public sealed class OrganizerExecuteResult
{
    public required int Moved { get; init; }

    public required IReadOnlyList<OrganizerFailure> Failed { get; init; }

    public required int SkippedNonMedia { get; init; }
}

/// <summary>持久化的上次选择记录。</summary>
public sealed class OrganizerState
{
    public string? LastSourceDir { get; init; }

    public string? LastOutputDir { get; init; }
}

/// <summary>内部快照条目：比公开计划多出源文件大小与修改时间，用于执行前的一致性校验。</summary>
public sealed class OrganizerPlanSnapshotItem
{
    public required string FileName { get; init; }

    public required string SourcePath { get; init; }

    public required DateTimeOffset TakenAt { get; init; }

    public required OrganizerTimeSource TimeSource { get; init; }

    public required string Year { get; init; }

    public required string TargetName { get; init; }

    public required string TargetPath { get; init; }

    /// <summary>预览时源文件大小（字节）。</summary>
    public required long Size { get; init; }

    /// <summary>预览时源文件修改时间（UTC ticks）。</summary>
    public required long MTimeTicks { get; init; }

    public OrganizerPlanItem ToPlanItem() => new()
    {
        FileName = FileName,
        SourcePath = SourcePath,
        TakenAt = TakenAt,
        TimeSource = TimeSource,
        Year = Year,
        TargetName = TargetName,
        TargetPath = TargetPath,
    };
}

/// <summary>一次扫描得到的完整计划快照。</summary>
public sealed class OrganizerPlanSnapshot
{
    public required string SourceDir { get; init; }

    public required string OutputDir { get; init; }

    public required IReadOnlyList<OrganizerPlanSnapshotItem> Items { get; init; }

    public required int SkippedNonMedia { get; init; }
}

/// <summary>扫描 / 整理进度：已完成数量、总数与当前文件。</summary>
public readonly record struct OrganizerProgress(int Completed, int Total, string? CurrentFile);

/// <summary>可向用户直接展示的校验 / 执行错误。</summary>
public sealed class OrganizerException : Exception
{
    public OrganizerException(string message)
        : base(message)
    {
    }

    public OrganizerException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
