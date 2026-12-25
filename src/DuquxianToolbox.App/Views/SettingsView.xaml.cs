using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using DuquxianToolbox.App.Services;

namespace DuquxianToolbox.App.Views;

/// <summary>「系统设置」页：整个工具箱自己的设置（开机自启动）与版本信息，与各插件无关。</summary>
public partial class SettingsView : UserControl
{
    private bool _suppress;

    /// <summary>操作失败时通知主窗口弹出提示条。</summary>
    public Action<string>? ShowError { get; set; }

    public SettingsView()
    {
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"v{version?.Major}.{version?.Minor}.{version?.Build}";
        Refresh();
    }

    /// <summary>每次进入页面时重新读取注册表里的真实状态。</summary>
    public void Refresh()
    {
        _suppress = true;
        try
        {
            AutoStartCheck.IsChecked = AutoStartService.IsEnabled();
        }
        finally
        {
            _suppress = false;
        }
    }

    private void AutoStartCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress)
        {
            return;
        }

        var enabled = AutoStartCheck.IsChecked == true;
        if (!AutoStartService.TrySetEnabled(enabled, AutoStartService.ExecutablePath, out var error))
        {
            Refresh();
            ShowError?.Invoke($"无法{(enabled ? "开启" : "关闭")}开机自启动：{error}");
        }
    }
}
