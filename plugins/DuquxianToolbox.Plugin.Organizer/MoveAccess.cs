using System.IO;

namespace DuquxianToolbox.Plugin.Organizer;

/// <summary>目录路径的规范化与已授权目录记录（对应 Electron 版 main/access.ts）。</summary>
public static class MoveAccess
{
    /// <summary>将目录规范化为绝对路径（与 Node 的 path.resolve 一致：去掉末尾多余的分隔符，根路径保留）。</summary>
    public static string NormalizeDirectory(string dir) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));

    internal static string ComparisonKey(string dir)
    {
        string normalized = NormalizeDirectory(dir);
        return OperatingSystem.IsWindows() ? normalized.ToLowerInvariant() : normalized;
    }
}

/// <summary>记录经原生选择框确认（或历史配置沿用）的目录，拒绝任意路径。</summary>
public sealed class ApprovedDirectories
{
    private readonly HashSet<string> _approved = new(StringComparer.Ordinal);

    public ApprovedDirectories(IEnumerable<string?>? initial = null)
    {
        if (initial is null)
        {
            return;
        }

        foreach (string? dir in initial)
        {
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Allow(dir);
            }
        }
    }

    /// <summary>登记目录并返回规范化后的绝对路径。</summary>
    public string Allow(string dir)
    {
        string normalized = MoveAccess.NormalizeDirectory(dir);
        _approved.Add(MoveAccess.ComparisonKey(normalized));
        return normalized;
    }

    public bool IsApproved(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir))
        {
            return false;
        }

        try
        {
            return _approved.Contains(MoveAccess.ComparisonKey(dir));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>校验目录已授权，返回规范化后的绝对路径。</summary>
    public string AssertApproved(string? dir)
    {
        if (!IsApproved(dir))
        {
            throw new OrganizerException("目录未通过选择确认，请重新选择文件夹");
        }

        return MoveAccess.NormalizeDirectory(dir!);
    }
}
