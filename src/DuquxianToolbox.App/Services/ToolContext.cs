using System.Runtime.InteropServices;
using System.Windows;
using DuquxianToolbox.Core;

namespace DuquxianToolbox.App.Services;

/// <summary><see cref="IToolContext"/> 的实现：把工具请求转发给设置服务与主窗口。</summary>
internal sealed class ToolContext : IToolContext
{
    private readonly SettingsService _settings;
    private readonly Action<string, NotificationLevel> _notify;

    public ToolContext(string toolId, SettingsService settings, Action<string, NotificationLevel> notify, IToolLogger logger)
    {
        ToolId = toolId;
        _settings = settings;
        _notify = notify;
        Log = logger.ForScope(toolId);
        DataDirectory = settings.GetToolDataDirectory(toolId);
    }

    public string ToolId { get; }

    public string DataDirectory { get; }

    public IToolLogger Log { get; }

    public string GetSetting(string key, string defaultValue = "")
        => _settings.GetToolSetting(ToolId, key, defaultValue);

    public void SetSetting(string key, string value)
        => _settings.SetToolSetting(ToolId, key, value);

    public void CopyText(string text)
    {
        // 剪贴板可能被其它程序短暂占用，重试几次再放弃
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, copy: true);
                return;
            }
            catch (COMException) when (attempt < 4)
            {
                Thread.Sleep(40);
            }
            catch (ExternalException)
            {
                _notify("剪贴板正被其它程序占用，复制失败，请稍后再试。", NotificationLevel.Warning);
                return;
            }
        }
    }

    public void Notify(string message, NotificationLevel level = NotificationLevel.Info)
        => _notify(message, level);
}
