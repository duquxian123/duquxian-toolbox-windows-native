namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>侧键可映射的系统/鼠标动作（移植自 shared/actions.ts）。</summary>
public static class MouseActions
{
    public static readonly IReadOnlyList<MouseAction> All = new[]
    {
        new MouseAction("left", "鼠标左键", "040100"),
        new MouseAction("right", "鼠标右键", "040200"),
        new MouseAction("middle", "鼠标中键", "040400"),
        new MouseAction("forward", "前进", "041000"),
        new MouseAction("backward", "后退", "040800"),
        new MouseAction("copy", "复制", "050106"),
        new MouseAction("paste", "粘贴", "050119"),
        new MouseAction("play", "播放/暂停", "02CD00"),
        new MouseAction("volume_down", "音量减", "02EA00"),
        new MouseAction("volume_up", "音量加", "02E900"),
        new MouseAction("mute", "静音", "02E200"),
        new MouseAction("player", "播放器", "028301"),
        new MouseAction("previous", "上一曲", "02B600"),
        new MouseAction("next", "下一曲", "02B500"),
        new MouseAction("email", "邮件", "028A01"),
        new MouseAction("calculator", "计算器", "029201"),
        new MouseAction("none", "无动作", "0F0001"),
    };

    public static readonly IReadOnlyDictionary<string, MouseAction> ByCode =
        All.ToDictionary(action => action.Code.ToUpperInvariant(), action => action, StringComparer.Ordinal);

    public static MouseAction? FindById(string id) => All.FirstOrDefault(action => action.Id == id);

    public static MouseAction? FindByCode(string code) =>
        ByCode.TryGetValue(code.ToUpperInvariant(), out var action) ? action : null;
}
