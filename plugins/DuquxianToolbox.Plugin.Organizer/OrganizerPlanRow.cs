using System.Globalization;

namespace DuquxianToolbox.Plugin.Organizer;

/// <summary>预览表格中一行的呈现状态（完全由计划与输出目录现状推导，不改变执行逻辑）。</summary>
public enum OrganizerItemStatus
{
    /// <summary>可直接整理。</summary>
    Ready,

    /// <summary>目标同名文件已存在，已自动顺延编号。</summary>
    Renamed,

    /// <summary>没读到拍摄时间，沿用文件修改时间。</summary>
    Estimated,

    /// <summary>目标年份目录被普通文件占用，移动预计会失败。</summary>
    Blocked,
}

/// <summary>预览列表的一行。</summary>
public sealed class OrganizerPlanRow
{
    public required string FileName { get; init; }

    public required string SourcePath { get; init; }

    public required string TargetPath { get; init; }

    public required string TargetName { get; init; }

    public required string Year { get; init; }

    /// <summary>如 "2024\2024-05-01.jpg"。</summary>
    public required string TargetText { get; init; }

    /// <summary>如 "2024-05-01 12:34"（本地时间）。</summary>
    public required string TakenAtText { get; init; }

    public required bool IsCaptured { get; init; }

    /// <summary>拍摄时间 / 文件时间。</summary>
    public required string TimeSourceText { get; init; }

    public required OrganizerItemStatus Status { get; init; }

    /// <summary>供 DataTrigger 使用的小写状态键：ready / renamed / estimated / blocked。</summary>
    public required string StatusKey { get; init; }

    public required string StatusText { get; init; }

    public required string StatusDetail { get; init; }

    public required bool IsPhoto { get; init; }

    public static OrganizerPlanRow Create(OrganizerPlanItem item, string? blockedReason)
    {
        DateTimeOffset local = item.TakenAt.ToLocalTime();
        string takenAtText = string.Create(
            CultureInfo.InvariantCulture,
            $"{local.Year:D4}-{local.Month:D2}-{local.Day:D2} {local.Hour:D2}:{local.Minute:D2}");
        string extension = OrganizerCore.GetExtension(item.FileName).ToLowerInvariant();
        string plainName = OrganizerCore.FormatDateName(local) + extension;
        bool renamed = !string.Equals(item.TargetName, plainName, StringComparison.Ordinal);
        bool captured = item.TimeSource == OrganizerTimeSource.Captured;

        OrganizerItemStatus status;
        string statusText;
        string detail;
        if (blockedReason is not null)
        {
            status = OrganizerItemStatus.Blocked;
            statusText = "异常";
            detail = blockedReason;
        }
        else if (renamed)
        {
            status = OrganizerItemStatus.Renamed;
            statusText = "自动编号";
            detail = "重名，已自动编号";
        }
        else if (!captured)
        {
            status = OrganizerItemStatus.Estimated;
            statusText = "按文件时间";
            detail = "无拍摄时间";
        }
        else
        {
            status = OrganizerItemStatus.Ready;
            statusText = "可整理";
            detail = "";
        }

        return new OrganizerPlanRow
        {
            FileName = item.FileName,
            SourcePath = item.SourcePath,
            TargetPath = item.TargetPath,
            TargetName = item.TargetName,
            Year = item.Year,
            TargetText = $"{item.Year}\\{item.TargetName}",
            TakenAtText = takenAtText,
            IsCaptured = captured,
            TimeSourceText = captured ? "拍摄时间" : "文件时间",
            Status = status,
            StatusKey = status.ToString().ToLowerInvariant(),
            StatusText = statusText,
            StatusDetail = detail,
            IsPhoto = OrganizerCore.IsImageFile(item.FileName),
        };
    }
}
