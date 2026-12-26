using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DuquxianToolbox.App.Services;
using DuquxianToolbox.App.Views;
using DuquxianToolbox.Core;
using Microsoft.Win32;

namespace DuquxianToolbox.App;

public partial class MainWindow : Window
{
    private const string DefaultToolGlyph = "\uE8A5";

    private readonly SettingsService _settings;
    private readonly ThemeService _theme;
    private readonly ToolboxLogger _logger;
    private readonly CancellationTokenSource _backgroundCts = new();
    private readonly List<Task> _backgroundTasks = new();
    private readonly DispatcherTimer _snackbarTimer;
    private readonly List<NavEntry> _navEntries = new();
    private readonly Dictionary<string, FrameworkElement> _pageCache = new(StringComparer.OrdinalIgnoreCase);

    private ToolLoadResult _loadResult = null!;
    private NavEntry? _currentEntry;
    private SettingsView? _settingsView;
    private FrameworkElement? _settingsPage;
    private TrayIconService? _trayIcon;
    private bool _exitRequested;
    private bool _initializing = true;

    public MainWindow(SettingsService settings, ThemeService theme, ToolboxLogger logger)
    {
        _settings = settings;
        _theme = theme;
        _logger = logger;

        InitializeComponent();

        _snackbarTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
        _snackbarTimer.Tick += (_, _) =>
        {
            _snackbarTimer.Stop();
            Snackbar.Visibility = Visibility.Collapsed;
        };

        _theme.ThemeChanged += OnThemeChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        SourceInitialized += (_, _) =>
        {
            ApplyBackdrop(forceRefresh: false);
            WindowFrame.Attach(this);
        };
        Loaded += OnLoaded;
        StateChanged += OnStateChanged;
        Closing += OnClosing;
        Closed += OnClosed;
        if (Application.Current is { } app)
        {
            app.SessionEnding += OnSessionEnding;
        }

        // 关闭窗口时缩到通知区域（托盘）；只有托盘右键菜单的「退出」才真正结束程序
        try
        {
            _trayIcon = new TrayIconService(ShowFromTray, ExitFromTray);
        }
        catch
        {
            // 托盘创建失败时按普通窗口运行：点关闭直接退出，不会出现窗口藏起来找不回的情况
            _trayIcon = null;
        }

        SyncThemeMenu();
        BuildNavigation();
        _initializing = false;
    }

    // ------------------------------------------------------------------ 启动与导航

    private void BuildNavigation()
    {
        var pluginsDirectory = Path.Combine(AppContext.BaseDirectory, "Plugins");
        _loadResult = new ToolLoader(pluginsDirectory).Load();

        var appLog = _logger.ForScope("app");
        foreach (var error in _loadResult.Errors)
        {
            appLog.Warn($"工具加载失败：{error}");
        }

        if (_loadResult.Tools.Count > 0)
        {
            appLog.Info(
                $"已加载 {_loadResult.Tools.Count} 个工具",
                new
                {
                    count = _loadResult.Tools.Count,
                    tools = _loadResult.Tools.Select(r => new { id = r.Module.Id, title = r.Module.Title, isPlugin = r.IsPlugin }),
                });
        }

        // 所有工具平铺在侧边栏，按 Order 排好序；没有首页，启动后直接进入第一个工具
        foreach (var registration in _loadResult.Tools)
        {
            _navEntries.Add(new NavEntry
            {
                Title = registration.Module.Title,
                Glyph = string.IsNullOrWhiteSpace(registration.Module.Glyph) ? DefaultToolGlyph : registration.Module.Glyph,
                Key = registration.Module.Id,
                Tool = registration,
            });

            if (registration.Module is IToolBackgroundProbe probe)
            {
                StartBackgroundProbe(registration, probe);
            }
        }

        NavList.ItemsSource = _navEntries;
    }

    /// <summary>为需要后台采样（实现 <see cref="IToolBackgroundProbe"/>）的工具启动随程序运行的后台任务，关闭窗口时统一取消。</summary>
    private void StartBackgroundProbe(ToolRegistration registration, IToolBackgroundProbe probe)
    {
        var probeContext = new ToolContext(registration.Module.Id, _settings, Notify, _logger);
        _backgroundTasks.Add(Task.Run(async () =>
        {
            try
            {
                await probe.RunAsync(probeContext, _backgroundCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 窗口关闭或程序退出时的正常取消
            }
            catch (Exception ex)
            {
                probeContext.Log.Error("后台任务异常退出", ex);
            }
        }));
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_navEntries.Count > 0)
        {
            NavigateTo(_navEntries[0]);
        }
        else
        {
            PageHost.Content = BuildNoToolsContent();
        }
    }

    private void NavigateTo(NavEntry entry)
    {
        if (!entry.IsChecked)
        {
            entry.IsChecked = true; // 通过绑定勾选对应的侧边栏项；若尚未勾选，Checked 事件会再调用本方法
        }

        ShowEntry(entry);
    }

    private void NavItem_Checked(object sender, RoutedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }

        if (sender is FrameworkElement { DataContext: NavEntry entry })
        {
            ShowEntry(entry);
        }
    }

    private void ShowEntry(NavEntry entry)
    {
        if (ReferenceEquals(_currentEntry, entry) || entry.Tool is not { } registration)
        {
            return;
        }

        if (SettingsNavButton.IsChecked == true)
        {
            SettingsNavButton.IsChecked = false;
        }

        _currentEntry = entry;
        PageHost.Content = GetOrCreateToolPage(registration);
    }

    // ------------------------------------------------------------------ 系统设置

    private void SettingsNav_Checked(object sender, RoutedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }

        ShowSettings();
    }

    private void ShowSettings()
    {
        foreach (var entry in _navEntries)
        {
            entry.IsChecked = false;
        }

        _currentEntry = null;

        if (_settingsPage is null)
        {
            _settingsPage = BuildSettingsPage();
        }

        _settingsView?.Refresh();
        PageHost.Content = _settingsPage;
    }

    private FrameworkElement BuildSettingsPage()
    {
        _settingsView = new SettingsView
        {
            ShowError = message => Notify(message, NotificationLevel.Error),
            Logger = _logger,
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        var title = new TextBlock { Text = "系统设置" };
        title.SetResourceReference(StyleProperty, "PageTitleStyle");
        title.FontSize = 26;
        header.Children.Add(title);

        Grid.SetRow(header, 0);
        grid.Children.Add(header);
        Grid.SetRow(_settingsView, 1);
        grid.Children.Add(_settingsView);
        return grid;
    }

    /// <summary>一个工具都没加载出来时的占位提示（通常是主程序文件损坏，或外部插件加载出错）。</summary>
    private FrameworkElement BuildNoToolsContent()
    {
        var border = new Border { Padding = new Thickness(20), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0) };
        border.SetResourceReference(StyleProperty, "CardBorderStyle");

        var panel = new StackPanel();
        var title = new TextBlock { Text = "没有找到可用的工具", FontSize = 15, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "ErrorTextBrush");
        panel.Children.Add(title);

        var lines = new List<string>
        {
            $"自带插件内嵌在主程序里；若仍为空，请重新获取完整的程序文件，或把外部插件 DLL 放进：{Path.Combine(AppContext.BaseDirectory, "Plugins")}",
        };
        lines.AddRange(_loadResult.Errors.Select(error => "· " + error));

        var detail = new TextBlock
        {
            Text = string.Join(Environment.NewLine, lines),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            FontSize = 13,
        };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        panel.Children.Add(detail);

        border.Child = panel;
        return border;
    }

    private FrameworkElement GetOrCreateToolPage(ToolRegistration registration)
    {
        if (_pageCache.TryGetValue(registration.Module.Id, out var cached))
        {
            return cached;
        }

        FrameworkElement content;
        try
        {
            var context = new ToolContext(registration.Module.Id, _settings, Notify, _logger);
            content = registration.Module.CreateView(context);
        }
        catch (Exception ex)
        {
            _logger.ForScope(registration.Module.Id).Error($"打开工具「{registration.Module.Title}」失败", ex);
            content = BuildErrorContent(registration, ex);
        }

        var page = BuildToolPage(registration, content);
        _pageCache[registration.Module.Id] = page;
        return page;
    }

    private FrameworkElement BuildToolPage(ToolRegistration registration, FrameworkElement content)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };

        var title = new TextBlock { Text = registration.Module.Title };
        title.SetResourceReference(StyleProperty, "PageTitleStyle");
        title.FontSize = 26;
        header.Children.Add(title);

        Grid.SetRow(header, 0);
        grid.Children.Add(header);
        Grid.SetRow(content, 1);
        grid.Children.Add(content);
        return grid;
    }

    private FrameworkElement BuildErrorContent(ToolRegistration registration, Exception ex)
    {
        var border = new Border { Padding = new Thickness(20), VerticalAlignment = VerticalAlignment.Top };
        border.SetResourceReference(StyleProperty, "CardBorderStyle");

        var panel = new StackPanel();
        var title = new TextBlock { Text = $"「{registration.Module.Title}」打开失败", FontSize = 15, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "ErrorTextBrush");
        panel.Children.Add(title);

        var detail = new TextBlock
        {
            Text = $"{ex.GetType().Name}: {ex.Message}",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            FontSize = 13,
        };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        panel.Children.Add(detail);

        border.Child = panel;
        return border;
    }

    // ------------------------------------------------------------------ 消息提示

    private void Notify(string message, NotificationLevel level)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => Notify(message, level));
            return;
        }

        if (level == NotificationLevel.Warning)
        {
            _logger.ForScope("ui").Warn(message);
        }
        else if (level == NotificationLevel.Error)
        {
            _logger.ForScope("ui").Error(message);
        }

        var (glyph, brushKey) = level switch
        {
            NotificationLevel.Success => ("\uE73E", "SuccessTextBrush"),
            NotificationLevel.Warning => ("\uE7BA", "WarningTextBrush"),
            NotificationLevel.Error => ("\uE783", "ErrorTextBrush"),
            _ => ("\uE946", "TextPrimaryBrush"),
        };

        SnackbarIcon.Text = glyph;
        SnackbarIcon.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        SnackbarText.Text = message;
        Snackbar.Visibility = Visibility.Visible;

        _snackbarTimer.Stop();
        _snackbarTimer.Start();
    }

    // ------------------------------------------------------------------ 标题栏与主题

    private void ApplyBackdrop(bool forceRefresh)
    {
        var micaApplied = WindowBackdrop.Apply(this, _theme.IsDark, forceRefresh);
        FallbackBackground.Visibility = micaApplied ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnThemeChanged(sender, e));
            return;
        }

        ApplyBackdrop(forceRefresh: true);
        UpdateThemeIcon();
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color))
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            _theme.RefreshFromSystem();
            SyncThemeMenu();
            UpdateThemeIcon();
        });
    }

    private void SyncThemeMenu()
    {
        ThemeSystemOption.IsChecked = _theme.Current == AppTheme.System;
        ThemeLightOption.IsChecked = _theme.Current == AppTheme.Light;
        ThemeDarkOption.IsChecked = _theme.Current == AppTheme.Dark;
        UpdateThemeIcon();
    }

    private void UpdateThemeIcon()
    {
        // 显示当前所处的外观：深色时显示月亮，浅色时显示太阳
        ThemeIcon.Text = _theme.IsDark ? "\uE708" : "\uE706";
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        SyncThemeMenu();
        ThemePopup.IsOpen = true;
    }

    private void ThemeOption_Checked(object sender, RoutedEventArgs e)
    {
        if (_initializing || sender is not FrameworkElement { Tag: string tag })
        {
            return;
        }

        var theme = ThemeService.Parse(tag);
        _settings.Current.Theme = ThemeService.ToSettingValue(theme);
        _settings.Save();
        _theme.Apply(theme);
        UpdateThemeIcon();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void OnStateChanged(object? sender, EventArgs e)
    {
        var maximized = WindowState == WindowState.Maximized;
        MaximizeIcon.Text = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? "向下还原" : "最大化";
        WindowBackdrop.UpdateCornerPreference(this);
    }

    // ------------------------------------------------------------------ 托盘与退出

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exitRequested || _trayIcon is not { IsAvailable: true })
        {
            return;
        }

        e.Cancel = true;
        Hide();
        _trayIcon.NotifyMinimizedOnce();
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        // Windows 关机 / 注销时直接退出，不拦在托盘里
        _exitRequested = true;
    }

    private void ShowFromTray()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(ShowFromTray);
            return;
        }

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            SetForegroundWindow(handle);
        }
    }

    private void ExitFromTray()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(ExitFromTray);
            return;
        }

        _exitRequested = true;
        _trayIcon?.Dispose();
        _trayIcon = null;
        Close();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        // 通知后台采样任务停止，但不等待它们结束，避免关窗/退出被卡住
        try
        {
            _backgroundCts.Cancel();
        }
        catch
        {
            // 取消失败不影响正常退出
        }

        _backgroundCts.Dispose();

        _theme.ThemeChanged -= OnThemeChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        if (Application.Current is { } app)
        {
            app.SessionEnding -= OnSessionEnding;
        }

        _trayIcon?.Dispose();
        _trayIcon = null;
        _logger.ForScope("app").Info("主窗口已关闭");
        _settings.Save();
    }
}
