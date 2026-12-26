namespace DuquxianToolbox.Core;

/// <summary>
/// 工具箱提供给每个工具的运行环境：专属数据目录、键值设置、剪贴板和消息提示。
/// </summary>
public interface IToolContext
{
    /// <summary>该工具专属的数据目录（已自动创建），可以在这里存放导出文件、缓存等。</summary>
    string DataDirectory { get; }

    /// <summary>读取该工具保存的一项设置；不存在时返回 <paramref name="defaultValue"/>。</summary>
    string GetSetting(string key, string defaultValue = "");

    /// <summary>保存该工具的一项设置。设置会立即写入磁盘，下次启动仍然有效。</summary>
    void SetSetting(string key, string value);

    /// <summary>把文本复制到系统剪贴板。</summary>
    void CopyText(string text);

    /// <summary>在窗口底部显示一条短暂的消息提示。</summary>
    void Notify(string message, NotificationLevel level = NotificationLevel.Info);

    /// <summary>此工具的日志入口，写入工具箱的统一日志。写日志失败不会影响正常功能。</summary>
    IToolLogger Log { get; }
}

/// <summary>消息提示的级别，决定提示条的颜色与图标。</summary>
public enum NotificationLevel
{
    Info,
    Success,
    Warning,
    Error,
}
