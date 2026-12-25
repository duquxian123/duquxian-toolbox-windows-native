using System.Windows;
using System.Windows.Threading;
using DuquxianToolbox.App.Services;

namespace DuquxianToolbox.App;

public partial class App : Application
{
    public SettingsService Settings { get; private set; } = null!;
    public ThemeService Theme { get; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        Settings = new SettingsService();
        AutoStartService.RepairPathIfEnabled(AutoStartService.ExecutablePath);
        Theme.Apply(ThemeService.Parse(Settings.Current.Theme));

        var window = new MainWindow(Settings, Theme);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Settings?.Save();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // 个人工具里未预料的异常不应直接让整个窗口消失：提示用户后继续运行
        MessageBox.Show(
            $"操作过程中出现了未处理的错误：\n\n{e.Exception.Message}",
            "独去闲工具箱",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        e.Handled = true;
    }
}
