using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using DuquxianToolbox.App.Services;
using DuquxianToolbox.Core;

namespace DuquxianToolbox.App;

public partial class App : Application
{
    public SettingsService Settings { get; private set; } = null!;
    public ThemeService Theme { get; } = new();
    public ToolboxLogger Log { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        Log = new ToolboxLogger();

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        var version = Assembly.GetExecutingAssembly().GetName().Version;
        Log.ForScope("app").Info(
            "程序启动",
            new
            {
                version = $"{version?.Major}.{version?.Minor}.{version?.Build}",
                os = Environment.OSVersion.VersionString,
                processPath = Environment.ProcessPath,
            });

        Settings = new SettingsService();
        AutoStartService.RepairPathIfEnabled(AutoStartService.ExecutablePath);
        Theme.Apply(ThemeService.Parse(Settings.Current.Theme));

        var window = new MainWindow(Settings, Theme, Log);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            Log?.ForScope("app").Info("程序退出", new { exitCode = e.ApplicationExitCode });
        }
        catch
        {
            // 日志失败不能影响退出与设置保存
        }

        Settings?.Save();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            Log?.ForScope("app").Error($"未处理的界面异常：{e.Exception.Message}", e.Exception);
        }
        catch
        {
            // 日志尚未初始化或写日志失败时仍要保证下面能提示用户
        }

        // 个人工具里未预料的异常不应直接让整个窗口消失：提示用户后继续运行
        MessageBox.Show(
            $"操作过程中出现了未处理的错误：\n\n{e.Exception.Message}",
            "独去闲工具箱",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        e.Handled = true;
    }

    private void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        try
        {
            var exception = e.ExceptionObject as Exception;
            Log?.ForScope("app").Error(
                $"未处理的异常，程序即将终止：{exception?.Message ?? e.ExceptionObject?.ToString()}",
                exception,
                new { exceptionType = e.ExceptionObject?.GetType().FullName, isTerminating = e.IsTerminating });
        }
        catch
        {
            // 进程终止前的最后记录，失败也无能为力
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();
        try
        {
            Log?.ForScope("app").Error("后台任务中未观察到的异常", e.Exception);
        }
        catch
        {
            // 日志失败不能把后台异常升级成进程崩溃
        }
    }
}
