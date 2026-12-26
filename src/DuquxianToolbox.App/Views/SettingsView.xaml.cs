using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using DuquxianToolbox.App.Services;
using Microsoft.Win32;

namespace DuquxianToolbox.App.Views;

/// <summary>「系统设置」页：整个工具箱自己的设置（开机自启动）、版本信息与日志，与各插件无关。</summary>
public partial class SettingsView : UserControl
{
    private bool _suppress;
    private ToolboxLogger? _logger;

    /// <summary>操作失败时通知主窗口弹出提示条。</summary>
    public Action<string>? ShowError { get; set; }

    /// <summary>通用日志器；主窗口在创建本页面后通过对象初始化器赋值。为 null 时日志相关按钮禁用。</summary>
    public ToolboxLogger? Logger
    {
        get => _logger;
        set
        {
            if (ReferenceEquals(_logger, value))
            {
                return;
            }

            _logger = value;
            UpdateLogInfo();
        }
    }

    public SettingsView()
    {
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"v{version?.Major}.{version?.Minor}.{version?.Build}";
        Refresh();
    }

    /// <summary>每次进入页面时重新读取注册表里的真实状态，并刷新日志信息。</summary>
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

        UpdateLogInfo();
    }

    /// <summary>刷新日志卡片：目录、文件数、占用大小以及按钮的可用状态。Logger 为 null 时不抛异常。</summary>
    private void UpdateLogInfo()
    {
        // Logger 可能早于控件初始化被赋值（虽然当前不会），这里做个兜底。
        if (LogInfoText is null || LogPathText is null || OpenLogFolderButton is null || ExportLogButton is null)
        {
            return;
        }

        var logger = _logger;
        if (logger is null)
        {
            LogPathText.Text = "日志目录：不可用";
            LogPathText.ToolTip = null;
            LogInfoText.Text = "日志不可用";
            OpenLogFolderButton.IsEnabled = false;
            ExportLogButton.IsEnabled = false;
            return;
        }

        try
        {
            var directory = logger.LogDirectory;
            // 访问 CurrentLogFilePath 可确保日志目录已存在（日志器尚未写入过时也能打开文件夹）。
            _ = logger.CurrentLogFilePath;

            var fileCount = logger.GetLogFiles().Count;
            var totalBytes = logger.GetTotalSizeBytes();

            LogPathText.Text = $"日志目录：{directory}";
            LogPathText.ToolTip = directory;
            LogInfoText.Text = $"共 {fileCount} 个文件，占用 {FormatSize(totalBytes)}";
            OpenLogFolderButton.IsEnabled = true;
            ExportLogButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            LogPathText.Text = "日志目录：不可用";
            LogPathText.ToolTip = null;
            LogInfoText.Text = $"读取日志信息失败：{ex.Message}";
            OpenLogFolderButton.IsEnabled = false;
            ExportLogButton.IsEnabled = false;
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024L * 1024)
        {
            return $"{bytes / 1024.0:0.0} KB";
        }

        if (bytes < 1024L * 1024 * 1024)
        {
            return $"{bytes / (1024.0 * 1024):0.0} MB";
        }

        return $"{bytes / (1024.0 * 1024 * 1024):0.0} GB";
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

    private void OpenLogFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var logger = _logger;
        if (logger is null)
        {
            ShowError?.Invoke("无法打开日志文件夹：日志不可用");
            return;
        }

        try
        {
            var directory = logger.LogDirectory;
            if (string.IsNullOrWhiteSpace(directory))
            {
                throw new InvalidOperationException("日志目录为空");
            }

            Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowError?.Invoke($"无法打开日志文件夹：{ex.Message}");
        }
    }

    private void ExportLogButton_Click(object sender, RoutedEventArgs e)
    {
        var logger = _logger;
        if (logger is null)
        {
            ShowError?.Invoke("导出日志失败：日志不可用");
            return;
        }

        var initialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrEmpty(initialDirectory) || !Directory.Exists(initialDirectory))
        {
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (!string.IsNullOrEmpty(documents) && Directory.Exists(documents))
            {
                initialDirectory = documents;
            }
        }

        var dialog = new SaveFileDialog
        {
            Title = "导出日志",
            Filter = "压缩包 (*.zip)|*.zip",
            DefaultExt = "zip",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"DuquxianToolbox-日志-{DateTime.Now:yyyyMMdd-HHmm}.zip",
            InitialDirectory = initialDirectory,
        };

        var owner = Window.GetWindow(this);
        var result = owner is not null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (result != true)
        {
            return;
        }

        try
        {
            var exported = logger.ExportBundle(dialog.FileName);
            var path = string.IsNullOrWhiteSpace(exported) ? dialog.FileName : exported;
            LogStatusText.Text = $"已导出到：{path}";
            LogStatusText.ToolTip = path;
            LogStatusText.Visibility = Visibility.Visible;
            UpdateLogInfo();
        }
        catch (Exception ex)
        {
            LogStatusText.Visibility = Visibility.Collapsed;
            ShowError?.Invoke($"导出日志失败：{ex.Message}");
        }
    }
}
