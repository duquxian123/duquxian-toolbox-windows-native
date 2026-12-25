using DuquxianToolbox.Core;

namespace DuquxianToolbox.Plugin.Organizer;

/// <summary>
/// 插件会话（对应 Electron 版 main/plugin.ts 注册的 IPC 处理）：
/// 维护已授权目录、上一次选择的文件夹，以及一次性预览凭证。
/// 通过 <see cref="IToolContext"/> 读写设置，替代 Electron 的 OrganizerStore / userData。
/// </summary>
public sealed class OrganizerController
{
    public const string SettingLastSourceDir = "lastSourceDir";
    public const string SettingLastOutputDir = "lastOutputDir";

    private readonly IToolContext _context;
    private readonly ApprovedDirectories _approved;
    private readonly PreviewStore _previews = new();
    private readonly object _gate = new();

    public OrganizerController(IToolContext context)
    {
        _context = context;
        _approved = new ApprovedDirectories(new[]
        {
            context.GetSetting(SettingLastSourceDir, ""),
            context.GetSetting(SettingLastOutputDir, ""),
        });
    }

    public OrganizerState GetState()
    {
        string source = _context.GetSetting(SettingLastSourceDir, "");
        string output = _context.GetSetting(SettingLastOutputDir, "");
        return new OrganizerState
        {
            LastSourceDir = string.IsNullOrWhiteSpace(source) ? null : source,
            LastOutputDir = string.IsNullOrWhiteSpace(output) ? null : output,
        };
    }

    /// <summary>
    /// 登记用户通过原生选择框或拖放确认的目录，并记住它。取消选择（<paramref name="chosenPath"/> 为空）时返回 null。
    /// </summary>
    public string? RegisterChosenDirectory(string kind, string? chosenPath)
    {
        if (kind is not ("source" or "output"))
        {
            throw new OrganizerException("文件夹类型无效");
        }

        if (string.IsNullOrEmpty(chosenPath))
        {
            return null;
        }

        string normalized = _approved.Allow(chosenPath);
        _context.SetSetting(kind == "source" ? SettingLastSourceDir : SettingLastOutputDir, normalized);
        return normalized;
    }

    /// <summary>扫描文件夹并生成带一次性预览凭证的计划。</summary>
    public OrganizerPlan Scan(
        string? sourceDir,
        string? outputDir,
        IProgress<OrganizerProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        (string source, string output) = ReadDirectories(sourceDir, outputDir);
        string approvedSource = _approved.AssertApproved(source);
        string approvedOutput = _approved.AssertApproved(output);

        // 新扫描先让旧凭证失效，即使扫描失败也不会遗留可执行凭证
        lock (_gate)
        {
            _previews.Clear();
        }

        cancellationToken.ThrowIfCancellationRequested();
        OrganizerPlanSnapshot snapshot = OrganizerCore.BuildPlanSnapshot(approvedSource, approvedOutput, progress, cancellationToken);
        lock (_gate)
        {
            return _previews.Create(snapshot);
        }
    }

    /// <summary>取消尚未执行的预览凭证（忽略空值，重复取消无副作用）。</summary>
    public void CancelPreview(string? previewId)
    {
        if (!string.IsNullOrEmpty(previewId))
        {
            lock (_gate)
            {
                _previews.Cancel(previewId);
            }
        }
    }

    /// <summary>取出凭证（取出即作废）并按快照校验后执行移动。</summary>
    public OrganizerExecuteResult Execute(
        string? previewId,
        string? sourceDir,
        string? outputDir,
        IProgress<OrganizerProgress>? progress = null)
    {
        (string source, string output) = ReadDirectories(sourceDir, outputDir);
        string approvedSource = _approved.AssertApproved(source);
        string approvedOutput = _approved.AssertApproved(output);
        string id = ReadPreviewId(previewId);

        OrganizerPlanSnapshot snapshot;
        lock (_gate)
        {
            snapshot = _previews.Take(id);
        }

        return OrganizerCore.ExecuteSnapshot(snapshot, approvedSource, approvedOutput, progress);
    }

    public void Stop()
    {
        lock (_gate)
        {
            _previews.Clear();
        }
    }

    private static (string Source, string Output) ReadDirectories(string? sourceDir, string? outputDir)
    {
        if (string.IsNullOrWhiteSpace(sourceDir) || string.IsNullOrWhiteSpace(outputDir))
        {
            throw new OrganizerException("文件夹参数无效");
        }

        return (sourceDir, outputDir);
    }

    private static string ReadPreviewId(string? previewId)
    {
        if (string.IsNullOrWhiteSpace(previewId))
        {
            throw new OrganizerException("预览已失效，请重新扫描");
        }

        return previewId;
    }
}
