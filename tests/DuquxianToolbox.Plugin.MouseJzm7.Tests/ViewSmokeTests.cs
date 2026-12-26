using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DuquxianToolbox.Core;

namespace DuquxianToolbox.Plugin.MouseJzm7.Tests;

/// <summary>
/// 界面冒烟测试：在真实 WPF 调度线程上加载主题、构造视图、触发 Loaded，验证首屏渲染、
/// 分区切换、新建宏与还原在无设备状态下都不会抛运行时异常。
/// </summary>
public class ViewSmokeTests
{
    private sealed class FakeContext : IToolContext
    {
        public FakeContext(string dataDirectory) => DataDirectory = dataDirectory;

        public string DataDirectory { get; }

        public string GetSetting(string key, string defaultValue = "") => defaultValue;

        public void SetSetting(string key, string value)
        {
        }

        public void CopyText(string text)
        {
        }

        public void Notify(string message, NotificationLevel level = NotificationLevel.Info)
        {
        }

        public IToolLogger Log { get; } = NullToolLogger.Instance;
    }

    private static void RunOnSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                action();
            }
            catch (Exception error)
            {
                failure = ExceptionDispatchInfo.Capture(error);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(40)), "UI 测试线程超时");
        failure?.Throw();
    }

    private static string FindThemesDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            string candidate = Path.Combine(directory.FullName, "src", "DuquxianToolbox.App", "Themes");
            if (File.Exists(Path.Combine(candidate, "Controls.xaml")) && File.Exists(Path.Combine(candidate, "Palette.Light.xaml")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("找不到工具箱主题目录 src\\DuquxianToolbox.App\\Themes");
    }

    private static void PumpFor(Dispatcher dispatcher, int milliseconds)
    {
        long deadline = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < deadline)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(15) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }

    private static void PumpUntil(Dispatcher dispatcher, Func<bool> condition)
    {
        long deadline = Environment.TickCount64 + 15000;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            PumpFor(dispatcher, 15);
        }
    }

    private static bool FileContains(string path, string text)
    {
        try
        {
            return File.Exists(path) && File.ReadAllText(path).Contains(text, StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>按逻辑树遍历动态生成的子元素（含 Border.Child、Panel.Children 等）。</summary>
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject dependencyObject)
            {
                yield return dependencyObject;
                foreach (var nested in Descendants(dependencyObject))
                {
                    yield return nested;
                }
            }
        }
    }

    /// <summary>面向用户的界面文案里不允许出现的内部术语。</summary>
    private static readonly string[] ForbiddenUiJargon =
    {
        "槽位", "按键槽位", "编码", "指令", "字节", "占位", "041000", "040800", "ITON", "不写入自定义映射",
    };

    private static void AssertNoJargon(DependencyObject root)
    {
        foreach (var block in Descendants(root).OfType<TextBlock>())
        {
            if (string.IsNullOrEmpty(block.Text))
            {
                continue;
            }

            foreach (string word in ForbiddenUiJargon)
            {
                Assert.False(block.Text.Contains(word, StringComparison.Ordinal), $"界面文案不应包含“{word}”：{block.Text}");
            }
        }
    }

    private static string FindPluginDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            string candidate = Path.Combine(directory.FullName, "plugins", "DuquxianToolbox.Plugin.MouseJzm7");
            if (File.Exists(Path.Combine(candidate, "Jzm7View.xaml")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("找不到 JZM7 插件目录");
    }

    [Fact]
    public void ViewSourceContainsNoTechnicalJargon()
    {
        string pluginDir = FindPluginDirectory();
        foreach (string file in new[] { "Jzm7View.xaml", "Jzm7View.xaml.cs" })
        {
            string content = File.ReadAllText(Path.Combine(pluginDir, file));
            foreach (string word in ForbiddenUiJargon)
            {
                Assert.False(content.Contains(word, StringComparison.Ordinal), $"{file} 不应包含“{word}”");
            }
        }
    }

    [Fact]
    public void LoadsRendersTabsAndMacroActionsInARealDispatcher()
    {
        RunOnSta(() =>
        {
            string themes = FindThemesDirectory();
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            if (app.Resources.MergedDictionaries.Count == 0)
            {
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(Path.Combine(themes, "Palette.Light.xaml")) });
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(Path.Combine(themes, "Controls.xaml")) });
            }

            string dataDir = Path.Combine(Path.GetTempPath(), "jzm7-view-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dataDir);
            string? previousTestFlag = Environment.GetEnvironmentVariable("TOOLBOX_TEST_USER_DATA");
            Environment.SetEnvironmentVariable("TOOLBOX_TEST_USER_DATA", dataDir);
            try
            {
                var view = new Jzm7View(new FakeContext(dataDir));
                var dispatcher = Dispatcher.CurrentDispatcher;

                T Find<T>(string name) where T : class
                    => view.FindName(name) as T ?? throw new InvalidOperationException($"找不到名为 {name} 的元素");

                bool DeviceBusy()
                    => (bool)(typeof(Jzm7View).GetField("_deviceBusy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view) ?? false);

                var mainRoot = Find<StackPanel>("MainRoot");
                var barHeadline = Find<TextBlock>("BarHeadline");
                var revertButton = Find<Button>("RevertButton");
                var applyButton = Find<Button>("ApplyButton");
                var deviceStateText = Find<TextBlock>("DeviceStateText");
                var dpiLevels = Find<StackPanel>("DpiLevelsPanel");
                string stateFilePath = Path.Combine(dataDir, "jzm7.json");

                // 1. 触发 Loaded：读取配置并尝试读取设备（无硬件时应显示未连接而不是报错）。
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent, view));
                PumpUntil(dispatcher, () => mainRoot.Visibility == Visibility.Visible && !DeviceBusy());

                Assert.Equal(Visibility.Visible, mainRoot.Visibility);
                Assert.Equal(Visibility.Collapsed, Find<Border>("LoadingCard").Visibility);
                Assert.Equal(Visibility.Collapsed, Find<Border>("LoadErrorCard").Visibility);
                Assert.True(deviceStateText.Text is "已连接" or "未连接");
                Assert.Equal("应用到设备", applyButton.Content);
                Assert.False(revertButton.IsEnabled);
                Assert.False(barHeadline.Text.Contains("未应用", StringComparison.Ordinal));
                Assert.InRange(dpiLevels.Children.Count, 2, 6);
                Assert.True(Find<StackPanel>("ResponseRowsPanel").Children.Count > 0);

                // 2. 切到“按键映射”：鼠标俯视图 + 两个可配置侧键 + 右侧编辑面板。
                var tabButtons = Find<RadioButton>("TabButtons");
                tabButtons.IsChecked = true;
                Assert.Equal(Visibility.Visible, Find<StackPanel>("ButtonsTab").Visibility);
                Assert.Equal(Visibility.Collapsed, Find<StackPanel>("PerformanceTab").Visibility);
                Assert.NotNull(Find<Viewbox>("MouseDiagram"));
                Assert.Equal(2, Find<StackPanel>("SideButtonListPanel").Children.Count);
                var mappingEditor = Find<StackPanel>("MappingEditorPanel");
                Assert.True(mappingEditor.Children.Count > 0);
                var buttonsTab = Find<StackPanel>("ButtonsTab");
                var frontKey = Find<RadioButton>("SideKeyFrontRadio");
                var rearKey = Find<RadioButton>("SideKeyRearRadio");
                Assert.True(frontKey.IsChecked);
                Assert.False(rearKey.IsChecked);
                Assert.Equal("前进", Find<TextBlock>("SideKeyFrontActionText").Text);
                Assert.Equal("后退", Find<TextBlock>("SideKeyRearActionText").Text);
                Assert.Contains(Descendants(mappingEditor).OfType<TextBlock>(), block => block.Text == "靠近滚轮的侧键");
                AssertNoJargon(buttonsTab);

                // 点击俯视图上的后侧按键：选中态与右侧编辑标题同步切换。
                rearKey.IsChecked = true;
                Assert.True(rearKey.IsChecked);
                Assert.False(frontKey.IsChecked);
                Assert.Contains(Descendants(mappingEditor).OfType<TextBlock>(), block => block.Text == "后侧按键");

                // 右侧“自定义组合键”：不显示原始码值，只显示可读状态；取消录入后提示尚未录入。
                var customPill = Descendants(mappingEditor).OfType<RadioButton>().First(pill => (pill.Content as string) == "自定义组合键");
                customPill.IsChecked = true;
                Assert.Contains(Descendants(mappingEditor).OfType<TextBlock>(), block => block.Text == "请按下组合键（Esc 取消）");
                var cancelCaptureButton = Descendants(mappingEditor).OfType<Button>()
                    .First(button => (button.Content as string)?.StartsWith("等待按键", StringComparison.Ordinal) == true);
                cancelCaptureButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains(Descendants(mappingEditor).OfType<TextBlock>(), block => block.Text == "尚未录入组合键");
                Assert.DoesNotContain(Descendants(mappingEditor).OfType<TextBlock>(), block => block.Text.Contains("050000", StringComparison.Ordinal));
                AssertNoJargon(buttonsTab);

                // 切回设备默认：俯视图读数同步为“设备默认”，编辑区不再有多余说明；然后还原保持干净状态。
                var defaultPill = Descendants(mappingEditor).OfType<RadioButton>().First(pill => (pill.Content as string) == "设备默认");
                defaultPill.IsChecked = true;
                var defaultPillAfter = Descendants(mappingEditor).OfType<RadioButton>().First(pill => (pill.Content as string) == "设备默认");
                Assert.True(defaultPillAfter.IsChecked);
                Assert.Equal("设备默认", Find<TextBlock>("SideKeyRearActionText").Text);
                Assert.DoesNotContain(Descendants(mappingEditor).OfType<TextBlock>(), block => block.Text == "选择动作" || block.Text == "组合键");
                AssertNoJargon(buttonsTab);
                revertButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(revertButton.IsEnabled);
                Assert.True(rearKey.IsChecked);
                Assert.False(frontKey.IsChecked);
                Assert.Equal("后退", Find<TextBlock>("SideKeyRearActionText").Text);

                // 3. 切到“宏”：默认无宏时应显示空状态（列表区是一张占位卡片）。
                var tabMacros = Find<RadioButton>("TabMacros");
                tabMacros.IsChecked = true;
                Assert.Equal(Visibility.Visible, Find<StackPanel>("MacrosTab").Visibility);
                var macroList = Find<StackPanel>("MacroListPanel");
                var macroEditor = Find<StackPanel>("MacroEditorPanel");
                var macroCaption = Find<TextBlock>("MacroListCaption");
                Assert.Equal("还没有宏", macroCaption.Text);
                Assert.True(macroEditor.Children.Count > 0);

                // 4. 新建宏：空宏立即进入本地保存基线（与旧实现一致），列表出现宏卡片、编辑区出现内容并写入文件。
                var addMacroButton = Find<Button>("AddMacroButton");
                addMacroButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                // 不要边写边读同一个文件（会与存储的原子替换抢文件锁）：先泵 500ms 让异步保存完成，再读一次。
                PumpFor(dispatcher, 500);

                Assert.Equal("1 个宏", macroCaption.Text);
                Assert.Single(macroList.Children);
                Assert.True(macroEditor.Children.Count > 0);
                Assert.False(revertButton.IsEnabled);
                Assert.False(barHeadline.Text.Contains("未应用", StringComparison.Ordinal));
                Assert.True(FileContains(stateFilePath, "新宏"));

                // 5. 在宏编辑器里“手动追加”一步：出现未应用的改动，应用栏高亮主按钮并启用“还原”。
                var keyBox = Descendants(macroEditor).OfType<TextBox>().First(box => box.ToolTip is string tip && tip.StartsWith("按键名", StringComparison.Ordinal));
                keyBox.Text = "A";
                var addStepButton = Descendants(macroEditor).OfType<Button>().First(button => (button.Content as string) == "添加");
                addStepButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.True(revertButton.IsEnabled);
                Assert.True(barHeadline.Text.Contains("未应用", StringComparison.Ordinal));
                Assert.Equal("1 个宏", macroCaption.Text);

                // 6. 还原：宏回到保存基线（0 步），编辑区回到空步骤状态，应用栏不再提示未应用改动。
                revertButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("1 个宏", macroCaption.Text);
                Assert.False(revertButton.IsEnabled);
                Assert.False(barHeadline.Text.Contains("未应用", StringComparison.Ordinal));
                Assert.Contains(Descendants(macroEditor).OfType<Button>(), button => (button.Content as string) == "开始录制");

                // 7. 删除宏只改内存，出现未应用的改动；还原后宏又回来。
                var deleteButton = Descendants(macroEditor).OfType<Button>().First(button => (button.Content as string) == "删除宏");
                deleteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("还没有宏", macroCaption.Text);
                Assert.True(revertButton.IsEnabled);
                Assert.True(barHeadline.Text.Contains("未应用", StringComparison.Ordinal));

                revertButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("1 个宏", macroCaption.Text);
                Assert.False(revertButton.IsEnabled);
                if (deviceStateText.Text == "未连接")
                {
                    Assert.False(applyButton.IsEnabled);
                }

                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent, view));
            }
            finally
            {
                Environment.SetEnvironmentVariable("TOOLBOX_TEST_USER_DATA", previousTestFlag);
                try
                {
                    if (Directory.Exists(dataDir))
                    {
                        Directory.Delete(dataDir, recursive: true);
                    }
                }
                catch
                {
                    // 清理失败不影响测试结果
                }
            }
        });
    }
}
