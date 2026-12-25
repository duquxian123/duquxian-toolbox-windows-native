namespace DuquxianToolbox.Plugin.Organizer;

/// <summary>将内部快照转换为可给界面展示的预览计划（不暴露文件大小、修改时间等身份信息）。</summary>
public static class OrganizerPlanMapper
{
    public static OrganizerPlan ToOrganizerPlan(OrganizerPlanSnapshot snapshot, string previewId) => new()
    {
        PreviewId = previewId,
        SourceDir = snapshot.SourceDir,
        OutputDir = snapshot.OutputDir,
        Items = snapshot.Items.Select(item => item.ToPlanItem()).ToList(),
        SkippedNonMedia = snapshot.SkippedNonMedia,
    };
}

/// <summary>只保留最近一次扫描的凭证，取出即删除，保证单次使用（对应 Electron 版 main/preview.ts）。</summary>
public sealed class PreviewStore
{
    private Entry? _current;

    private sealed record Entry(string PreviewId, OrganizerPlanSnapshot Snapshot);

    public OrganizerPlan Create(OrganizerPlanSnapshot snapshot)
    {
        string previewId = Guid.NewGuid().ToString();
        _current = new Entry(previewId, snapshot);
        return OrganizerPlanMapper.ToOrganizerPlan(snapshot, previewId);
    }

    public OrganizerPlanSnapshot Take(string previewId)
    {
        Entry? entry = _current;
        if (entry is null || !string.Equals(entry.PreviewId, previewId, StringComparison.Ordinal))
        {
            throw new OrganizerException("预览已失效，请重新扫描");
        }

        _current = null;
        return entry.Snapshot;
    }

    public void Cancel(string previewId)
    {
        if (_current is not null && string.Equals(_current.PreviewId, previewId, StringComparison.Ordinal))
        {
            _current = null;
        }
    }

    public void Clear() => _current = null;
}
