using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DuquxianToolbox.Core;

namespace DuquxianToolbox.Plugin.MouseJzm7;

/// <summary>
/// JZM7 鼠标驱动界面：顶部设备状态卡 + 配置档案/分区切换 + 性能 / 按键映射 / 宏三个编辑区 + 固定底部应用栏。
/// 协议与业务逻辑全部在 Jzm7Protocol / MouseJzm7Service 中，这里只负责交互与呈现。
/// </summary>
public partial class Jzm7View : UserControl
{
    private static readonly (string Id, string Title, string Hint)[] SideButtons =
    {
        (MouseButtonIds.Key5, "靠近滚轮的侧键", "鼠标左侧靠前的侧键"),
        (MouseButtonIds.Key4, "后侧按键", "鼠标左侧靠后的侧键"),
    };

    private static readonly Regex ColorPattern = new("^#[0-9A-F]{6}$", RegexOptions.CultureInvariant);

    private readonly IToolContext _context;

    private MouseJzm7Service? _service;
    private MouseState? _state;
    private MouseState? _savedState;
    private MouseDeviceStatus _device = DeviceStatus.CreateDisconnected(0);
    private IReadOnlyList<MouseDeviceCandidate> _devices = Array.Empty<MouseDeviceCandidate>();
    private string? _selectedDeviceId;
    private string? _deviceError;
    private string? _loadError;

    private string _tab = "performance";
    private string _selectedSideKey = MouseButtonIds.Key5;
    private string? _selectedMacroId;

    private bool _recording;
    private readonly Stopwatch _recordClock = new();
    private double _lastStepAt;
    private string? _captureBinding;
    private bool _isViewLoaded;

    private string _addStepLabel = "";
    private string _addStepDelay = "50";
    private bool _addStepDown = true;
    private string? _addStepError;

    private bool _busy;
    private bool _deviceBusy;
    private bool _suppress;
    private (string Message, NotificationLevel Level)? _lastResult;

    private bool _loaded;
    private Window? _hookedWindow;
    private bool _keyboardHooked;

    public Jzm7View(IToolContext context)
    {
        _context = context;
        InitializeComponent();
    }

    // ================================================================== 生命周期

    private async void View_Loaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            UpdateKeyboardHook();
            return;
        }

        _loaded = true;
        _isViewLoaded = true;
        try
        {
            _service = await Task.Run(() => MouseJzm7Service.CreateAsync(_context.DataDirectory, log: _context.Log));
            _state = _service.GetState();
            _savedState = _state.Clone();
            _loadError = null;
        }
        catch (Exception error)
        {
            _context.Log.Error("加载 JZM7 配置失败", error);
            if (!_isViewLoaded)
            {
                return;
            }

            _loadError = error.Message;
            RenderAll();
            _context.Notify($"读取 JZM7 配置失败：{error.Message}", NotificationLevel.Error);
            return;
        }

        // 加载期间用户已切到别的工具：不要再渲染或触发 HID 读取
        if (!_isViewLoaded)
        {
            return;
        }

        RenderAll();
        await RefreshDeviceCoreAsync(notify: false);
    }

    private void View_Unloaded(object sender, RoutedEventArgs e)
    {
        _isViewLoaded = false;
        if (_recording)
        {
            _recording = false;
            _recordClock.Stop();
        }

        // 离开页面时必须同时放弃组合键录入，否则窗口级键盘钩子会一直吞掉其它页面的按键
        _captureBinding = null;
        _addStepError = null;
        UpdateKeyboardHook();
    }

    // ================================================================== 状态辅助

    private static MouseProfile ActiveProfileOf(MouseState state)
        => state.FindProfile(state.ActiveProfileId) ?? state.Profiles[0];

    private MouseProfile ActiveProfile => ActiveProfileOf(_state!);

    private MouseProfile? SavedProfileOfActive => _savedState?.FindProfile(_state!.ActiveProfileId);

    private static bool IsBindingModified(MouseProfile? saved, MouseProfile current, string id)
    {
        if (saved == null || !saved.Bindings.TryGetValue(id, out var savedBinding) || savedBinding == null
            || !current.Bindings.TryGetValue(id, out var currentBinding) || currentBinding == null)
        {
            return false;
        }

        return Jzm7Json.Serialize(savedBinding) != Jzm7Json.Serialize(currentBinding);
    }

    private static bool IsMacroModified(MouseProfile? saved, MouseMacro macro)
    {
        var savedMacro = saved?.Macros.FirstOrDefault(item => item.Id == macro.Id);
        return savedMacro == null || Jzm7Json.Serialize(savedMacro) != Jzm7Json.Serialize(macro);
    }

    private static bool IsSensitivityModified(MouseProfile? saved, int index, MouseSensitivity current)
    {
        if (saved == null || index >= saved.Sensitivities.Count)
        {
            return false;
        }

        var savedSensitivity = saved.Sensitivities[index];
        return savedSensitivity.Value != current.Value
            || !string.Equals(savedSensitivity.Color, current.Color, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsProfileModified(MouseState? savedState, MouseState? state, string profileId)
    {
        var saved = savedState?.FindProfile(profileId);
        var current = state?.FindProfile(profileId);
        return saved != null && current != null && Jzm7Json.Serialize(saved) != Jzm7Json.Serialize(current);
    }

    /// <summary>只修改内存状态、清空上次结果，不触发重绘（用于输入框提交等场景）。</summary>
    private void UpdateProfileQuiet(Func<MouseProfile, MouseProfile> update)
    {
        if (_state == null)
        {
            return;
        }

        _state = ProfileState.UpdateProfileById(_state, _state.ActiveProfileId, update);
        _lastResult = null;
    }

    private void UpdateProfileAndRender(Func<MouseProfile, MouseProfile> update)
    {
        UpdateProfileQuiet(update);
        RenderAll();
    }

    private void UpdateBindingQuiet(string id, Action<ButtonBinding> update)
    {
        UpdateProfileQuiet(profile =>
        {
            if (profile.Bindings.TryGetValue(id, out var binding) && binding != null)
            {
                update(binding);
            }

            return profile;
        });
    }

    private void ScheduleRender()
        => Dispatcher.BeginInvoke(new Action(RenderAll), DispatcherPriority.Background);

    private static Brush HexBrush(string? hex)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex ?? "") is Color color)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }
        }
        catch
        {
            // 非法颜色按灰色显示
        }

        return Brushes.Gray;
    }

    // ================================================================== 渲染总入口

    private void RenderAll()
    {
        if (!_loaded)
        {
            return;
        }

        bool ready = _state != null && _savedState != null && _loadError == null;
        LoadingCard.Visibility = !ready && _loadError == null ? Visibility.Visible : Visibility.Collapsed;
        LoadErrorCard.Visibility = _loadError != null ? Visibility.Visible : Visibility.Collapsed;
        if (_loadError != null)
        {
            LoadErrorText.Text = _loadError;
        }

        MainRoot.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;

        _suppress = true;
        try
        {
            if (ready)
            {
                MainRoot.IsEnabled = !_busy;
                RenderDeviceCard();
                RenderProfilePills();
                RenderTabVisibility();
                RenderPerformance();
                RenderButtons();
                RenderMacros();
            }

            RenderBar();
        }
        finally
        {
            _suppress = false;
        }

        UpdateKeyboardHook();
    }

    // ================================================================== 设备状态卡

    private void RenderDeviceCard()
    {
        bool connected = _device.Connected;

        DeviceBadge.SetResourceReference(Border.BackgroundProperty, connected ? "AccentBrush" : "ControlBackgroundBrush");
        DeviceBadge.SetResourceReference(Border.BorderBrushProperty, connected ? "AccentBrush" : "ControlStrokeBrush");
        DeviceBadgeGlyph.SetResourceReference(TextBlock.ForegroundProperty, connected ? "AccentForegroundBrush" : "TextTertiaryBrush");

        DeviceNameText.Text = connected && !string.IsNullOrWhiteSpace(_device.Product)
            ? _device.Product
            : _devices.Count > 0 ? _devices[0].Product : "JZ M7 Receiver";

        DeviceStateText.Text = connected ? "已连接" : "未连接";
        DeviceStateText.SetResourceReference(TextBlock.ForegroundProperty, connected ? "AccentTextBrush" : "TextTertiaryBrush");
        DeviceStateBadge.SetResourceReference(Border.BackgroundProperty, connected ? "AccentSubtleBrush" : "ControlBackgroundBrush");

        if (connected || _deviceError == null)
        {
            DeviceSubtitleText.Text = "";
            DeviceSubtitleText.Visibility = Visibility.Collapsed;
        }
        else
        {
            DeviceSubtitleText.Text = $"读取失败：{_deviceError}";
            DeviceSubtitleText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorTextBrush");
            DeviceSubtitleText.Visibility = Visibility.Visible;
        }

        DeviceStatsPanel.Children.Clear();
        if (connected)
        {
            DeviceStatsPanel.Visibility = Visibility.Visible;
            DeviceStatsPanel.Children.Add(Ui.MakeStat("固件", _device.Firmware ?? "--", _device.Firmware != null ? "TextPrimaryBrush" : "TextTertiaryBrush"));
            DeviceStatsPanel.Children.Add(Ui.MakeStat("电量", _device.Battery is int battery ? $"{battery}%" : "--", _device.Battery != null ? "TextPrimaryBrush" : "TextTertiaryBrush"));
        }
        else
        {
            DeviceStatsPanel.Visibility = Visibility.Collapsed;
        }

        DeviceListPanel.Children.Clear();
        if (_devices.Count > 1)
        {
            DeviceListSection.Visibility = Visibility.Visible;
            foreach (var device in _devices)
            {
                string id = device.Id;
                var content = new StackPanel();
                content.Children.Add(Ui.MakeText(device.Product, 13, null, FontWeights.SemiBold));
                string sub = device.SerialNumber != null ? device.SerialNumber : ShortDevicePath(device.Id);
                content.Children.Add(Ui.MakeText(sub, 11.5, "TextTertiaryBrush"));

                var radio = new RadioButton
                {
                    GroupName = "Jzm7Device",
                    Content = content,
                    IsChecked = _selectedDeviceId == id,
                    Margin = new Thickness(0, 0, 8, 6),
                    MinWidth = 180,
                };
                radio.SetResourceReference(FrameworkElement.StyleProperty, "SelectCardRadioStyle");
                radio.Checked += (_, _) =>
                {
                    if (_suppress || _busy || _deviceBusy)
                    {
                        return;
                    }

                    if (_selectedDeviceId == id)
                    {
                        return;
                    }

                    _selectedDeviceId = id;
                    _ = RefreshDeviceCoreAsync(notify: true);
                };
                DeviceListPanel.Children.Add(radio);
            }
        }
        else
        {
            DeviceListSection.Visibility = Visibility.Collapsed;
        }

        ReadDeviceButton.Content = _deviceBusy ? "正在读取…" : (connected ? "重新读取" : "连接 / 读取");
        ReadDeviceButton.SetResourceReference(FrameworkElement.StyleProperty, connected ? "SecondaryButtonStyle" : "PrimaryButtonStyle");
        ReadDeviceButton.IsEnabled = !_deviceBusy && !_busy;
        RefreshDevicesButton.IsEnabled = !_deviceBusy && !_busy;
    }

    private static string ShortDevicePath(string id)
    {
        string trimmed = id.TrimEnd('\\', '/');
        int slash = trimmed.LastIndexOfAny(new[] { '\\', '/' });
        string tail = slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
        if (tail.Length > 34)
        {
            tail = "…" + tail[^33..];
        }

        return tail;
    }

    private void ApplyRefreshResult(DeviceRefreshResult result)
    {
        _devices = result.Devices ?? Array.Empty<MouseDeviceCandidate>();
        if (_devices.Count > 0 && (string.IsNullOrEmpty(_selectedDeviceId) || !_devices.Any(device => device.Id == _selectedDeviceId)))
        {
            _selectedDeviceId = _devices[0].Id;
        }

        _device = result.Status ?? DeviceStatus.CreateDisconnected();
        _deviceError = result.Error;
    }

    private async Task RefreshDeviceCoreAsync(bool notify)
    {
        if (_service == null || _deviceBusy || _busy)
        {
            return;
        }

        _deviceBusy = true;
        RenderDeviceCard();

        DeviceRefreshResult result;
        try
        {
            result = await _service.RefreshDeviceAsync(_selectedDeviceId);
        }
        catch (Exception error)
        {
            _context.Log.Error("刷新 JZM7 设备失败", error, new { deviceId = _selectedDeviceId });
            result = new DeviceRefreshResult(DeviceStatus.CreateDisconnected(), _devices, error.Message);
        }

        _deviceBusy = false;
        ApplyRefreshResult(result);

        if (notify)
        {
            if (_device.Connected)
            {
                _context.Notify($"已读取 {_device.Product} 状态", NotificationLevel.Success);
            }
            else if (_deviceError != null)
            {
                _context.Notify(_deviceError, NotificationLevel.Error);
            }
            else
            {
                _context.Notify("未检测到接收器", NotificationLevel.Warning);
            }
        }

        RenderAll();
    }

    private async void ReadDevice_Click(object sender, RoutedEventArgs e)
    {
        await RefreshDeviceCoreAsync(notify: true);
    }

    private async void RefreshDevices_Click(object sender, RoutedEventArgs e)
    {
        await RefreshDeviceCoreAsync(notify: true);
    }

    // ================================================================== 配置档案与分区切换

    private void RenderProfilePills()
    {
        ProfilePanel.Children.Clear();
        if (_state == null)
        {
            return;
        }

        foreach (var profile in _state.Profiles)
        {
            string id = profile.Id;
            bool active = id == _state.ActiveProfileId;
            bool modified = IsProfileModified(_savedState, _state, id);

            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock
            {
                Text = profile.Name,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (active)
            {
                content.Children.Add(new TextBlock
                {
                    Text = "当前",
                    FontSize = 11,
                    Margin = new Thickness(6, 1, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = 0.85,
                });
            }

            if (modified)
            {
                content.Children.Add(new TextBlock
                {
                    Text = "· 已修改",
                    FontSize = 11,
                    Margin = new Thickness(4, 1, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = 0.9,
                });
            }

            var pill = new RadioButton
            {
                Content = content,
                GroupName = "Jzm7Profile",
                IsChecked = active,
                Tag = id,
                VerticalAlignment = VerticalAlignment.Center,
            };
            pill.SetResourceReference(FrameworkElement.StyleProperty, "PillRadioButtonStyle");
            pill.ToolTip = "切换配置档案";
            pill.Checked += ProfilePill_Checked;
            ProfilePanel.Children.Add(pill);
        }
    }

    private async void ProfilePill_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppress || sender is not RadioButton { Tag: string id })
        {
            return;
        }

        await SelectProfileAsync(id);
    }

    private async Task SelectProfileAsync(string id)
    {
        if (_state == null || _savedState == null || _busy || _state.ActiveProfileId == id)
        {
            return;
        }

        StopRecording(silent: true);
        _captureBinding = null;
        _selectedMacroId = null;
        _addStepError = null;
        _lastResult = null;

        _state = _state.Clone();
        _state.ActiveProfileId = id;
        RenderAll();

        try
        {
            if (_service != null)
            {
                await _service.SetActiveProfileAsync(id);
            }

            _savedState = ProfileState.MarkActiveProfileSaved(_savedState, id);
        }
        catch (Exception error)
        {
            _context.Log.Error("切换 JZM7 当前预设失败", error, new { profileId = id });
            _lastResult = (error.Message, NotificationLevel.Error);
            _context.Notify(error.Message, NotificationLevel.Error);
        }

        RenderAll();
    }

    private void RenderTabVisibility()
    {
        TabPerformance.IsChecked = _tab == "performance";
        TabButtons.IsChecked = _tab == "buttons";
        TabMacros.IsChecked = _tab == "macros";
        PerformanceTab.Visibility = _tab == "performance" ? Visibility.Visible : Visibility.Collapsed;
        ButtonsTab.Visibility = _tab == "buttons" ? Visibility.Visible : Visibility.Collapsed;
        MacrosTab.Visibility = _tab == "macros" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppress || sender is not RadioButton { Tag: string tag } || _tab == tag)
        {
            return;
        }

        StopRecording(silent: true);
        _captureBinding = null;
        _addStepError = null;
        _tab = tag;
        RenderAll();
    }

    // ================================================================== 性能分区

    private void RenderPerformance()
    {
        if (_state == null)
        {
            return;
        }

        var profile = ActiveProfile;
        var saved = SavedProfileOfActive;

        LevelCountPanel.Children.Clear();
        for (int count = 2; count <= 6; count++)
        {
            int selectedCount = count;
            var pill = Ui.MakePill($"{count} 档", "Jzm7LevelCount", profile.LevelIndex == count - 2, (_, _) =>
            {
                if (_suppress || ActiveProfile.LevelIndex == selectedCount - 2)
                {
                    return;
                }

                UpdateProfileAndRender(current =>
                {
                    current.LevelIndex = selectedCount - 2;
                    current.DpiIndex = Math.Min(current.DpiIndex, current.LevelIndex + 1);
                    return current;
                });
            }, $"{count} 档");
            LevelCountPanel.Children.Add(pill);
        }

        if (_device.Connected && _device.DpiIndex is int deviceDpi)
        {
            DeviceDpiBadge.Visibility = Visibility.Visible;
            DeviceDpiBadgeText.Text = $"设备第 {deviceDpi + 1} 档";
        }
        else
        {
            DeviceDpiBadge.Visibility = Visibility.Collapsed;
        }

        DpiLevelsPanel.Children.Clear();
        int visibleLevels = Math.Min(profile.LevelIndex + 2, profile.Sensitivities.Count);
        for (int index = 0; index < visibleLevels; index++)
        {
            int levelIndex = index;
            var sensitivity = profile.Sensitivities[index];
            bool active = profile.DpiIndex == index;
            bool modified = IsSensitivityModified(saved, index, sensitivity)
                || (active && saved != null && saved.DpiIndex != profile.DpiIndex);

            var row = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 6),
                BorderThickness = new Thickness(1),
            };
            row.SetResourceReference(Border.BackgroundProperty, active ? "AccentSubtleBrush" : "ControlBackgroundBrush");
            row.SetResourceReference(Border.BorderBrushProperty, active ? "AccentBrush" : "ControlStrokeBrush");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var select = Ui.MakePill($"第 {index + 1} 档", "Jzm7DpiLevel", active, (_, _) =>
            {
                if (_suppress || ActiveProfile.DpiIndex == levelIndex)
                {
                    return;
                }

                UpdateProfileAndRender(current =>
                {
                    current.DpiIndex = levelIndex;
                    return current;
                });
            }, "设为鼠标当前使用的 DPI 档位");
            grid.Children.Add(select);

            var dot = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = HexBrush(sensitivity.Color),
                BorderThickness = new Thickness(1),
            };
            dot.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeHoverBrush");
            dot.ToolTip = "指示灯颜色";
            Grid.SetColumn(dot, 1);
            grid.Children.Add(dot);

            var edits = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 0) };
            var valueBox = MakeCommitBox(sensitivity.Value.ToString(CultureInfo.InvariantCulture), 78, box => CommitDpiValue(levelIndex, box), "100–12000 DPI，按 50 取整", "MonoFontFamily");
            edits.Children.Add(valueBox);
            var unit = Ui.MakeText("DPI", 12, "TextTertiaryBrush");
            unit.VerticalAlignment = VerticalAlignment.Center;
            unit.Margin = new Thickness(6, 0, 0, 0);
            edits.Children.Add(unit);

            var colorBox = MakeCommitBox(sensitivity.Color, 88, box => CommitDpiColor(levelIndex, box), "指示灯颜色 #RRGGBB", "MonoFontFamily", maxLength: 7);
            colorBox.Margin = new Thickness(16, 0, 0, 0);
            edits.Children.Add(colorBox);
            Grid.SetColumn(edits, 2);
            grid.Children.Add(edits);

            var badges = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            if (active)
            {
                badges.Children.Add(Ui.MakeText("当前档位", 11.5, "AccentTextBrush", FontWeights.SemiBold));
            }

            if (modified)
            {
                var tag = Ui.MakeTag("已修改", "WarningTextBrush");
                tag.Margin = new Thickness(active ? 8 : 0, 0, 0, 0);
                badges.Children.Add(tag);
            }

            Grid.SetColumn(badges, 3);
            grid.Children.Add(badges);

            row.Child = grid;
            DpiLevelsPanel.Children.Add(row);
        }

        RenderResponseRows(profile);
    }

    private void RenderResponseRows(MouseProfile profile)
    {
        ResponseRowsPanel.Children.Clear();

        var ratePills = new WrapPanel();
        for (int index = 0; index < Jzm7Protocol.PollingRates.Length; index++)
        {
            int rateIndex = index;
            ratePills.Children.Add(Ui.MakePill($"{Jzm7Protocol.PollingRates[index]} Hz", "Jzm7Rate", profile.RateIndex == index, (_, _) =>
            {
                if (_suppress || ActiveProfile.RateIndex == rateIndex)
                {
                    return;
                }

                UpdateProfileAndRender(current => { current.RateIndex = rateIndex; return current; });
            }));
        }

        AddResponseRow("回报率", "USB 上报频率，越高越跟手", ratePills);

        var lodPills = new WrapPanel();
        lodPills.Children.Add(Ui.MakePill("1 mm", "Jzm7Lod", profile.LodIndex == 0, (_, _) =>
        {
            if (_suppress || ActiveProfile.LodIndex == 0)
            {
                return;
            }

            UpdateProfileAndRender(current => { current.LodIndex = 0; return current; });
        }));
        lodPills.Children.Add(Ui.MakePill("2 mm", "Jzm7Lod", profile.LodIndex == 1, (_, _) =>
        {
            if (_suppress || ActiveProfile.LodIndex == 1)
            {
                return;
            }

            UpdateProfileAndRender(current => { current.LodIndex = 1; return current; });
        }));
        AddResponseRow("抬起高度", "鼠标抬离桌面超过该高度后停止追踪", lodPills);

        var debouncePills = new WrapPanel();
        for (int index = 0; index < Jzm7Protocol.DebounceValues.Length; index++)
        {
            int debounceIndex = index;
            debouncePills.Children.Add(Ui.MakePill($"{Jzm7Protocol.DebounceValues[index]} ms", "Jzm7Debounce", profile.DebounceIndex == index, (_, _) =>
            {
                if (_suppress || ActiveProfile.DebounceIndex == debounceIndex)
                {
                    return;
                }

                UpdateProfileAndRender(current => { current.DebounceIndex = debounceIndex; return current; });
            }));
        }

        AddResponseRow("消抖时间", "按键按下后的防抖等待，越短触发越快", debouncePills);

        var ledCheck = new CheckBox { Content = "启用", IsChecked = profile.BatteryLed, VerticalAlignment = VerticalAlignment.Center, MinHeight = 28 };
        ledCheck.Checked += (_, _) =>
        {
            if (_suppress || ActiveProfile.BatteryLed)
            {
                return;
            }

            UpdateProfileAndRender(current => { current.BatteryLed = true; return current; });
        };
        ledCheck.Unchecked += (_, _) =>
        {
            if (_suppress || !ActiveProfile.BatteryLed)
            {
                return;
            }

            UpdateProfileAndRender(current => { current.BatteryLed = false; return current; });
        };
        AddResponseRow("电量指示灯", "仅保存在配置档案中", ledCheck);

        var wakeCheck = new CheckBox { Content = "启用", IsChecked = profile.WakeUp, VerticalAlignment = VerticalAlignment.Center, MinHeight = 28 };
        wakeCheck.Checked += (_, _) =>
        {
            if (_suppress || ActiveProfile.WakeUp)
            {
                return;
            }

            UpdateProfileAndRender(current => { current.WakeUp = true; return current; });
        };
        wakeCheck.Unchecked += (_, _) =>
        {
            if (_suppress || !ActiveProfile.WakeUp)
            {
                return;
            }

            UpdateProfileAndRender(current => { current.WakeUp = false; return current; });
        };
        AddResponseRow("唤醒", "仅保存在配置档案中", wakeCheck);
    }

    private void AddResponseRow(string label, string? toolTip, FrameworkElement control, bool divider = true)
    {
        if (ResponseRowsPanel.Children.Count > 0 && divider)
        {
            var line = new Border { Height = 1, Margin = new Thickness(0, 10, 0, 10) };
            line.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
            ResponseRowsPanel.Children.Add(line);
        }

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var labelBlock = Ui.MakeText(label, 13, "TextPrimaryBrush", FontWeights.SemiBold);
        labelBlock.Margin = new Thickness(4, 0, 12, 0);
        labelBlock.VerticalAlignment = control is WrapPanel or StackPanel ? VerticalAlignment.Top : VerticalAlignment.Center;
        if (toolTip != null)
        {
            labelBlock.ToolTip = toolTip;
        }

        grid.Children.Add(labelBlock);

        control.VerticalAlignment = control is WrapPanel or StackPanel ? VerticalAlignment.Top : VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        ResponseRowsPanel.Children.Add(grid);
    }

    private void CommitDpiValue(int index, TextBox box)
    {
        if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            ScheduleRender();
            return;
        }

        int value = Math.Max(100, Math.Min(12000, parsed));
        var sensitivity = index < ActiveProfile.Sensitivities.Count ? ActiveProfile.Sensitivities[index] : null;
        if (sensitivity == null || sensitivity.Value == value)
        {
            ScheduleRender();
            return;
        }

        UpdateProfileQuiet(current =>
        {
            if (index < current.Sensitivities.Count)
            {
                current.Sensitivities[index].Value = value;
            }

            return current;
        });
        ScheduleRender();
    }

    private void CommitDpiColor(int index, TextBox box)
    {
        string text = box.Text.Trim().ToUpperInvariant();
        if (text.Length == 6 && !text.StartsWith('#'))
        {
            text = "#" + text;
        }

        if (!ColorPattern.IsMatch(text))
        {
            ScheduleRender();
            return;
        }

        var sensitivity = index < ActiveProfile.Sensitivities.Count ? ActiveProfile.Sensitivities[index] : null;
        if (sensitivity == null || string.Equals(sensitivity.Color, text, StringComparison.Ordinal))
        {
            ScheduleRender();
            return;
        }

        UpdateProfileQuiet(current =>
        {
            if (index < current.Sensitivities.Count)
            {
                current.Sensitivities[index].Color = text;
            }

            return current;
        });
        ScheduleRender();
    }

    // ================================================================== 按键映射分区

    private void RenderButtons()
    {
        if (_state == null)
        {
            return;
        }

        var profile = ActiveProfile;
        if (profile.Bindings == null || !profile.Bindings.ContainsKey(_selectedSideKey))
        {
            _selectedSideKey = MouseButtonIds.Key5;
        }

        var saved = SavedProfileOfActive;
        var bindings = profile.Bindings;

        // 俯视图：两个可配置侧键的选中态与当前动作
        ButtonBinding? frontBinding = null;
        ButtonBinding? rearBinding = null;
        if (bindings != null)
        {
            if (bindings.TryGetValue(MouseButtonIds.Key5, out var front))
            {
                frontBinding = front;
            }

            if (bindings.TryGetValue(MouseButtonIds.Key4, out var rear))
            {
                rearBinding = rear;
            }
        }

        SideKeyFrontRadio.IsChecked = _selectedSideKey == MouseButtonIds.Key5;
        SideKeyRearRadio.IsChecked = _selectedSideKey == MouseButtonIds.Key4;
        SideKeyFrontActionText.Text = frontBinding == null ? "" : DescribeBindingShort(profile, frontBinding);
        SideKeyRearActionText.Text = rearBinding == null ? "" : DescribeBindingShort(profile, rearBinding);
        SideKeyFrontActionText.ToolTip = frontBinding == null ? null : DescribeBinding(profile, frontBinding);
        SideKeyRearActionText.ToolTip = rearBinding == null ? null : DescribeBinding(profile, rearBinding);
        SideKeyFrontRadio.ToolTip = "靠近滚轮的侧键 · " + SideKeyFrontActionText.Text;
        SideKeyRearRadio.ToolTip = "后侧按键 · " + SideKeyRearActionText.Text;

        SideButtonListPanel.Children.Clear();
        foreach (var item in SideButtons)
        {
            string id = item.Id;
            if (bindings == null || !bindings.TryGetValue(id, out var binding) || binding == null)
            {
                continue;
            }

            bool active = _selectedSideKey == id;
            bool modified = IsBindingModified(saved, profile, id);

            var content = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(Ui.MakeText(item.Title, 13, null, FontWeights.SemiBold));
            if (modified)
            {
                var tag = Ui.MakeTag("已修改", "WarningTextBrush");
                tag.Margin = new Thickness(8, 0, 0, 0);
                head.Children.Add(tag);
            }

            content.Children.Add(head);

            var summary = Ui.MakeText(DescribeBinding(profile, binding), 12, "TextSecondaryBrush", trim: true);
            summary.Margin = new Thickness(0, 3, 0, 0);
            content.Children.Add(summary);

            var radio = new RadioButton
            {
                GroupName = "Jzm7SideButton",
                Content = content,
                IsChecked = active,
                ToolTip = item.Hint,
            };
            radio.SetResourceReference(FrameworkElement.StyleProperty, "SelectCardRadioStyle");
            radio.Checked += (_, _) => SelectSideKey(id);
            SideButtonListPanel.Children.Add(radio);
        }

        RenderMappingEditor(profile);
    }

    /// <summary>俯视图上的侧键与下方读数卡共用：切换当前编辑的侧键。</summary>
    private void SelectSideKey(string id)
    {
        if (_suppress || _selectedSideKey == id)
        {
            return;
        }

        StopRecording(silent: true);
        _captureBinding = null;
        _selectedSideKey = id;
        RenderAll();
    }

    private void SideKeyRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppress)
        {
            return;
        }

        SelectSideKey(ReferenceEquals(sender, SideKeyRearRadio) ? MouseButtonIds.Key4 : MouseButtonIds.Key5);
    }

    private static string BindingOption(ButtonBinding binding)
    {
        if (string.IsNullOrEmpty(binding.Code) || binding.Code == "ffffff")
        {
            return "default";
        }

        if (binding.Code.StartsWith("10", StringComparison.Ordinal))
        {
            return "macro";
        }

        return MouseActions.FindByCode(binding.Code) != null ? "action" : "custom";
    }

    private static int ParsedLoopCount(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        string trimmed = text.Trim();
        if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || double.IsNaN(number) || number == 0)
        {
            return 0;
        }

        return (int)Math.Max(0, Math.Min(0xffff, number));
    }

    private static int EffectiveLoop(ButtonBinding binding, MouseMacro macro)
    {
        int explicitLoop = ParsedLoopCount(binding.MacroLoopCount);
        return explicitLoop != 0 ? explicitLoop : Math.Max(0, Math.Min(0xffff, macro.LoopCount));
    }

    /// <summary>侧键当前动作的简短描述（俯视图旁、读数卡用），不暴露底层字段。</summary>
    private static string DescribeBindingShort(MouseProfile profile, ButtonBinding binding)
    {
        if (string.IsNullOrEmpty(binding.Code) || binding.Code == "ffffff")
        {
            return "设备默认";
        }

        if (binding.Code.StartsWith("10", StringComparison.Ordinal))
        {
            var macro = profile.Macros.FirstOrDefault(item => item.Id == binding.MacroId || item.Title == binding.Title);
            return macro == null ? "宏已删除" : $"宏：{macro.Title}";
        }

        var action = MouseActions.FindByCode(binding.Code);
        if (action != null)
        {
            return action.Label;
        }

        return binding.Title.Length > 0 && binding.Title != "组合键" ? binding.Title : "未录入";
    }

    private static string DescribeBinding(MouseProfile profile, ButtonBinding binding)
    {
        if (string.IsNullOrEmpty(binding.Code) || binding.Code == "ffffff")
        {
            return "设备默认";
        }

        if (binding.Code.StartsWith("10", StringComparison.Ordinal))
        {
            var macro = profile.Macros.FirstOrDefault(item => item.Id == binding.MacroId || item.Title == binding.Title);
            if (macro == null)
            {
                return "宏已删除";
            }

            return $"宏：{macro.Title} · 循环 {EffectiveLoop(binding, macro)} 次";
        }

        var action = MouseActions.FindByCode(binding.Code);
        if (action != null)
        {
            return action.Label;
        }

        return binding.Title.Length > 0 && binding.Title != "组合键" ? binding.Title : "未录入组合键";
    }

    private void RenderMappingEditor(MouseProfile profile)
    {
        MappingEditorPanel.Children.Clear();
        string id = _selectedSideKey;
        if (!profile.Bindings.TryGetValue(id, out var binding) || binding == null)
        {
            return;
        }

        var saved = SavedProfileOfActive;
        bool modified = IsBindingModified(saved, profile, id);
        string option = BindingOption(binding);
        string sideTitle = SideButtons.First(item => item.Id == id).Title;

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(Ui.MakeText(sideTitle, 15, "TextPrimaryBrush", FontWeights.SemiBold));
        if (modified)
        {
            var tag = Ui.MakeTag("已修改", "WarningTextBrush");
            tag.Margin = new Thickness(8, 0, 0, 0);
            head.Children.Add(tag);
        }

        MappingEditorPanel.Children.Add(head);

        // 映射类型
        var typeCaption = Ui.MakeText("映射类型", 12.5, "TextSecondaryBrush", FontWeights.SemiBold);
        typeCaption.Margin = new Thickness(0, 14, 0, 6);
        MappingEditorPanel.Children.Add(typeCaption);

        var typePanel = new WrapPanel();
        typePanel.Children.Add(Ui.MakePill("设备默认", "Jzm7BindingType", option == "default", (_, _) =>
        {
            if (_suppress || BindingOption(ActiveProfile.Bindings[id]) == "default")
            {
                return;
            }

            ApplyDefaultBinding(id);
        }, "恢复设备默认"));

        typePanel.Children.Add(Ui.MakePill("鼠标与系统动作", "Jzm7BindingType", option == "action", (_, _) =>
        {
            if (_suppress || BindingOption(ActiveProfile.Bindings[id]) == "action")
            {
                return;
            }

            var action = MouseActions.FindById(id == MouseButtonIds.Key4 ? "backward" : "forward") ?? MouseActions.All[0];
            ApplyActionBinding(id, action);
        }, "复制、粘贴、音量等系统动作"));

        typePanel.Children.Add(Ui.MakePill("宏", "Jzm7BindingType", option == "macro", (_, _) =>
        {
            if (_suppress || BindingOption(ActiveProfile.Bindings[id]) == "macro")
            {
                return;
            }

            var current = ActiveProfile;
            var currentBinding = current.Bindings[id];
            var macro = current.Macros.FirstOrDefault(item => item.Id == currentBinding.MacroId) ?? current.Macros.FirstOrDefault();
            if (macro == null)
            {
                _context.Log.Warn("选择宏绑定失败：还没有宏", new { profileId = current.Id, button = id });
                _context.Notify("还没有宏，请先新建", NotificationLevel.Warning);
                RenderAll();
                return;
            }

            ApplyMacroBinding(id, macro, resetLoop: true);
        }, "触发一个宏"));

        typePanel.Children.Add(Ui.MakePill("自定义组合键", "Jzm7BindingType", option == "custom", (_, _) =>
        {
            if (_suppress || BindingOption(ActiveProfile.Bindings[id]) == "custom")
            {
                return;
            }

            ApplyCustomBinding(id, startCapture: true);
        }, "发送键盘组合键"));
        MappingEditorPanel.Children.Add(typePanel);

        // 类型对应的子编辑区
        switch (option)
        {
            case "default":
            {
                break;
            }

            case "action":
            {
                var caption = Ui.MakeText("选择动作", 12.5, "TextSecondaryBrush", FontWeights.SemiBold);
                caption.Margin = new Thickness(0, 12, 0, 6);
                MappingEditorPanel.Children.Add(caption);
                string? currentActionId = MouseActions.FindByCode(binding.Code)?.Id;
                var actionPanel = new WrapPanel();
                foreach (var action in MouseActions.All)
                {
                    var targetAction = action;
                    actionPanel.Children.Add(Ui.MakePill(targetAction.Label, "Jzm7ActionChoice", currentActionId == targetAction.Id, (_, _) =>
                    {
                        if (_suppress)
                        {
                            return;
                        }

                        var current = ActiveProfile.Bindings[id];
                        if (string.Equals(current.Code, targetAction.Code, StringComparison.OrdinalIgnoreCase)
                            && current.MacroId.Length == 0
                            && current.Title == targetAction.Label)
                        {
                            return;
                        }

                        ApplyActionBinding(id, targetAction);
                    }));
                }

                MappingEditorPanel.Children.Add(actionPanel);
                break;
            }

            case "macro":
            {
                var caption = Ui.MakeText("选择宏", 12.5, "TextSecondaryBrush", FontWeights.SemiBold);
                caption.Margin = new Thickness(0, 12, 0, 6);
                MappingEditorPanel.Children.Add(caption);

                var macros = profile.Macros;
                if (macros.Count == 0)
                {
                    MappingEditorPanel.Children.Add(MakeInfoBox("暂无宏"));
                }
                else
                {
                    var macroPanel = new WrapPanel();
                    foreach (var macro in macros)
                    {
                        var targetMacro = macro;
                        bool selected = binding.MacroId == targetMacro.Id;
                        macroPanel.Children.Add(Ui.MakePill(targetMacro.Title, "Jzm7MacroChoice", selected, (_, _) =>
                        {
                            if (_suppress)
                            {
                                return;
                            }

                            var current = ActiveProfile;
                            var matched = current.Macros.FirstOrDefault(item => item.Id == targetMacro.Id);
                            if (matched == null)
                            {
                                RenderAll();
                                return;
                            }

                            var currentBinding = current.Bindings[id];
                            if (currentBinding.MacroId == matched.Id && currentBinding.Code.StartsWith("10", StringComparison.Ordinal))
                            {
                                return;
                            }

                            ApplyMacroBinding(id, matched, resetLoop: true);
                        }, $"{targetMacro.Steps.Count} 步"));
                    }

                    MappingEditorPanel.Children.Add(macroPanel);

                    var matchedMacro = macros.FirstOrDefault(item => item.Id == binding.MacroId)
                        ?? macros.FirstOrDefault(item => item.Title == binding.Title);
                    if (matchedMacro == null)
                    {
                        var warning = Ui.MakeHint("宏已删除，请重新选择", "WarningTextBrush");
                        warning.Margin = new Thickness(0, 4, 0, 0);
                        MappingEditorPanel.Children.Add(warning);
                    }
                    else
                    {
                        int parsedLoop = ParsedLoopCount(binding.MacroLoopCount);
                        var loopRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
                        var loopLabel = Ui.MakeText("循环次数", 12.5, "TextSecondaryBrush");
                        loopLabel.VerticalAlignment = VerticalAlignment.Center;
                        loopLabel.Margin = new Thickness(0, 0, 8, 0);
                        loopRow.Children.Add(loopLabel);
                        var loopBox = MakeCommitBox(parsedLoop.ToString(CultureInfo.InvariantCulture), 64, box => CommitBindingLoop(id, box), "0 沿用宏设置", "MonoFontFamily", maxLength: 5);
                        loopRow.Children.Add(loopBox);
                        var loopHint = Ui.MakeText(
                            parsedLoop == 0 ? $"沿用宏（{matchedMacro.LoopCount} 次）" : "次",
                            11.5,
                            "TextTertiaryBrush");
                        loopHint.VerticalAlignment = VerticalAlignment.Center;
                        loopHint.Margin = new Thickness(8, 0, 0, 0);
                        loopRow.Children.Add(loopHint);
                        MappingEditorPanel.Children.Add(loopRow);
                    }
                }

                break;
            }

            default:
            {
                bool capturing = _captureBinding == id;
                var caption = Ui.MakeText("组合键", 12.5, "TextSecondaryBrush", FontWeights.SemiBold);
                caption.Margin = new Thickness(0, 12, 0, 6);
                MappingEditorPanel.Children.Add(caption);

                var captureRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
                bool hasShortcut = binding.Title.Length > 0 && binding.Title != "组合键";
                var captureButton = Ui.MakeButton(
                    capturing ? "等待按键…（Esc 取消）" : (hasShortcut ? $"重新录入（{binding.Title}）" : "录入组合键"),
                    capturing ? "PrimaryButtonStyle" : "SecondaryButtonStyle",
                    (_, _) =>
                    {
                        if (_suppress)
                        {
                            return;
                        }

                        if (_captureBinding == id)
                        {
                            _captureBinding = null;
                            RenderAll();
                        }
                        else
                        {
                            StopRecording(silent: true);
                            _captureBinding = id;
                            RenderAll();
                        }
                    });
                captureRow.Children.Add(captureButton);
                MappingEditorPanel.Children.Add(captureRow);

                var status = Ui.MakeText(
                    capturing
                        ? "请按下组合键（Esc 取消）"
                        : hasShortcut
                            ? $"当前组合键：{binding.Title}"
                            : "尚未录入组合键",
                    12,
                    hasShortcut || capturing ? "AccentTextBrush" : "WarningTextBrush",
                    wrap: true);
                status.Margin = new Thickness(0, 8, 0, 0);
                MappingEditorPanel.Children.Add(status);
                break;
            }
        }
    }

    private static Border MakeInfoBox(string text)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 6, 0, 0),
            BorderThickness = new Thickness(1),
        };
        border.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeBrush");
        border.Child = Ui.MakeText(text, 12.5, "TextSecondaryBrush", wrap: true);
        return border;
    }

    private void ApplyDefaultBinding(string id)
    {
        UpdateBindingQuiet(id, binding =>
        {
            binding.Code = "ffffff";
            binding.Title = "设备默认";
            binding.MacroId = "";
        });
        _captureBinding = null;
        RenderAll();
    }

    private void ApplyActionBinding(string id, MouseAction action)
    {
        UpdateBindingQuiet(id, binding =>
        {
            binding.Code = action.Code;
            binding.Title = action.Label;
            binding.MacroId = "";
        });
        _captureBinding = null;
        RenderAll();
    }

    private void ApplyMacroBinding(string id, MouseMacro macro, bool resetLoop)
    {
        UpdateBindingQuiet(id, binding =>
        {
            binding.Code = "100077";
            binding.Title = macro.Title;
            binding.MacroId = macro.Id;
            if (resetLoop)
            {
                binding.MacroLoopCount = Math.Max(0, Math.Min(0xffff, macro.LoopCount)).ToString(CultureInfo.InvariantCulture);
            }
        });
        _captureBinding = null;
        RenderAll();
    }

    private void ApplyCustomBinding(string id, bool startCapture)
    {
        UpdateBindingQuiet(id, binding =>
        {
            binding.Code = "050000";
            binding.Title = "组合键";
            binding.MacroId = "";
        });
        _captureBinding = startCapture ? id : null;
        RenderAll();
    }

    private void CommitBindingLoop(string id, TextBox box)
    {
        if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            ScheduleRender();
            return;
        }

        int value = Math.Max(0, Math.Min(0xffff, parsed));
        UpdateBindingQuiet(id, binding => binding.MacroLoopCount = value.ToString(CultureInfo.InvariantCulture));
        ScheduleRender();
    }

    // ================================================================== 宏分区

    private void RenderMacros()
    {
        if (_state == null)
        {
            return;
        }

        var profile = ActiveProfile;
        var saved = SavedProfileOfActive;
        var selected = profile.Macros.FirstOrDefault(macro => macro.Id == _selectedMacroId) ?? profile.Macros.FirstOrDefault();

        MacroListCaption.Text = profile.Macros.Count == 0 ? "还没有宏" : $"{profile.Macros.Count} 个宏";
        AddMacroButton.IsEnabled = profile.Macros.Count < 100;

        MacroListPanel.Children.Clear();
        if (profile.Macros.Count == 0)
        {
            var empty = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 14, 12, 14),
                BorderThickness = new Thickness(1),
            };
            empty.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
            empty.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeBrush");
            var stack = new StackPanel();
            stack.Children.Add(Ui.MakeText("还没有宏", 13, "TextSecondaryBrush", FontWeights.SemiBold));
            var hint = Ui.MakeHint("点击「新建」创建");
            hint.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(hint);
            empty.Child = stack;
            MacroListPanel.Children.Add(empty);
        }
        else
        {
            foreach (var macro in profile.Macros)
            {
                var target = macro;
                bool active = target.Id == selected?.Id;
                bool modified = IsMacroModified(saved, target);

                var content = new StackPanel();
                var head = new StackPanel { Orientation = Orientation.Horizontal };
                var title = Ui.MakeText(target.Title.Length > 0 ? target.Title : "（未命名）", 13.5, null, FontWeights.SemiBold, trim: true);
                title.MaxWidth = 132;
                head.Children.Add(title);
                if (modified)
                {
                    var tag = Ui.MakeTag("已修改", "WarningTextBrush");
                    tag.Margin = new Thickness(8, 0, 0, 0);
                    head.Children.Add(tag);
                }

                content.Children.Add(head);
                var sub = Ui.MakeText($"{target.Steps.Count} 步 · 循环 {target.LoopCount}", 11.5, "TextTertiaryBrush");
                sub.Margin = new Thickness(0, 3, 0, 0);
                content.Children.Add(sub);

                var radio = new RadioButton
                {
                    GroupName = "Jzm7MacroList",
                    Content = content,
                    IsChecked = active,
                    Margin = new Thickness(0, 0, 0, 6),
                };
                radio.SetResourceReference(FrameworkElement.StyleProperty, "SelectCardRadioStyle");
                radio.Checked += (_, _) =>
                {
                    if (_suppress || _selectedMacroId == target.Id)
                    {
                        return;
                    }

                    StopRecording(silent: true);
                    _captureBinding = null;
                    _selectedMacroId = target.Id;
                    _addStepError = null;
                    RenderAll();
                };
                MacroListPanel.Children.Add(radio);
            }
        }

        RenderMacroEditor(profile, saved, selected);
    }

    private void RenderMacroEditor(MouseProfile profile, MouseProfile? saved, MouseMacro? macro)
    {
        MacroEditorPanel.Children.Clear();
        if (macro == null)
        {
            var empty = new StackPanel { Margin = new Thickness(0, 26, 0, 26), HorizontalAlignment = HorizontalAlignment.Center };
            var glyph = new TextBlock
            {
                Text = "\uE962",
                FontFamily = (FontFamily)FindResource("IconFontFamily"),
                FontSize = 28,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
            empty.Children.Add(glyph);

            var title = Ui.MakeText("选择一个宏", 14, "TextSecondaryBrush", FontWeights.SemiBold);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            title.Margin = new Thickness(0, 10, 0, 0);
            empty.Children.Add(title);

            var emptyHint = Ui.MakeText("点击「新建」创建宏", 12, "TextTertiaryBrush");
            emptyHint.HorizontalAlignment = HorizontalAlignment.Center;
            emptyHint.Margin = new Thickness(0, 4, 0, 0);
            empty.Children.Add(emptyHint);
            MacroEditorPanel.Children.Add(empty);
            return;
        }

        var target = macro;
        bool modified = IsMacroModified(saved, target);
        bool recording = _recording;

        // 标题行（窄窗口下标签自动换行）
        var head = new WrapPanel();
        var titleBox = MakeCommitBox(target.Title, 220, box => CommitMacroTitle(target.Id, box), "宏名称", null, maxLength: 40);
        titleBox.FontWeight = FontWeights.SemiBold;
        titleBox.FontSize = 14;
        head.Children.Add(titleBox);
        if (modified)
        {
            var tag = Ui.MakeTag("已修改", "WarningTextBrush");
            tag.Margin = new Thickness(8, 0, 0, 0);
            head.Children.Add(tag);
        }

        if (recording)
        {
            var recTag = Ui.MakeTag("● 正在录制", "ErrorTextBrush");
            recTag.Margin = new Thickness(8, 0, 0, 0);
            head.Children.Add(recTag);
        }

        MacroEditorPanel.Children.Add(head);
        head.Margin = new Thickness(0, 0, 0, 10);

        // 操作按钮
        var actions = new WrapPanel();
        var recordButton = Ui.MakeButton(recording ? "停止录制" : "开始录制", recording ? "SecondaryButtonStyle" : "PrimaryButtonStyle", (_, _) =>
        {
            if (_suppress)
            {
                return;
            }

            if (_recording)
            {
                StopRecording();
            }
            else
            {
                StartRecording(target.Id);
            }
        }, recording ? "停止录制（Esc）" : "开始录制");
        actions.Children.Add(recordButton);

        var clearButton = Ui.MakeButton("清空步骤", "SecondaryButtonStyle", (_, _) =>
        {
            if (_suppress)
            {
                return;
            }

            UpdateProfileAndRender(current =>
            {
                var item = current.Macros.FirstOrDefault(candidate => candidate.Id == target.Id);
                item?.Steps.Clear();
                return current;
            });
        }, "清空步骤");
        clearButton.Margin = new Thickness(8, 0, 0, 0);
        clearButton.IsEnabled = !recording && target.Steps.Count > 0;
        actions.Children.Add(clearButton);

        var deleteButton = Ui.MakeButton("删除宏", "SecondaryButtonStyle", (_, _) =>
        {
            if (_suppress)
            {
                return;
            }

            StopRecording(silent: true);
            _selectedMacroId = null;
            _addStepError = null;
            UpdateProfileAndRender(current =>
            {
                current.Macros.RemoveAll(candidate => candidate.Id == target.Id);
                return current;
            });
        }, "删除当前宏");
        deleteButton.Margin = new Thickness(8, 0, 0, 0);
        deleteButton.IsEnabled = !recording;
        actions.Children.Add(deleteButton);
        MacroEditorPanel.Children.Add(actions);

        // 超出长度上限时给出简短提示（上限作为步骤数的提示）
        int byteLength = Jzm7Protocol.EncodeMacro(target).Length;
        bool tooLong = byteLength > 255;
        if (tooLong)
        {
            var limitText = Ui.MakeText($"步骤过多，超出宏上限（{target.Steps.Count} 步），请精简", 11.5, "WarningTextBrush", wrap: true);
            limitText.Margin = new Thickness(0, 6, 0, 0);
            MacroEditorPanel.Children.Add(limitText);
        }

        // 默认循环次数
        var loopRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 12) };
        var loopLabel = Ui.MakeText("循环次数", 12.5, "TextSecondaryBrush");
        loopLabel.VerticalAlignment = VerticalAlignment.Center;
        loopLabel.Margin = new Thickness(0, 0, 8, 0);
        loopRow.Children.Add(loopLabel);
        loopRow.Children.Add(MakeCommitBox(target.LoopCount.ToString(CultureInfo.InvariantCulture), 64, box => CommitMacroLoop(target.Id, box), "0–65535，侧键为 0 时使用", "MonoFontFamily", maxLength: 5));
        var loopHint = Ui.MakeText("侧键设为 0 时使用", 11.5, "TextTertiaryBrush");
        loopHint.VerticalAlignment = VerticalAlignment.Center;
        loopHint.Margin = new Thickness(8, 0, 0, 0);
        loopRow.Children.Add(loopHint);
        MacroEditorPanel.Children.Add(loopRow);

        // 步骤列表标题
        var stepsHead = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var stepsTitle = Ui.MakeText("按键步骤", 12.5, "TextSecondaryBrush", FontWeights.SemiBold);
        stepsHead.Children.Add(stepsTitle);
        var stepsCount = Ui.MakeText($"{target.Steps.Count} 步", 11.5, "TextTertiaryBrush");
        stepsCount.HorizontalAlignment = HorizontalAlignment.Right;
        stepsHead.Children.Add(stepsCount);
        MacroEditorPanel.Children.Add(stepsHead);

        // 步骤列表
        if (target.Steps.Count == 0)
        {
            var empty = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 16, 12, 16),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 8),
            };
            empty.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
            empty.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeBrush");
            var tips = Ui.MakeText(
                recording ? "按下任意键，Esc 停止" : "还没有步骤",
                12,
                recording ? "AccentTextBrush" : "TextTertiaryBrush",
                wrap: true);
            tips.TextAlignment = TextAlignment.Center;
            empty.Child = tips;
            MacroEditorPanel.Children.Add(empty);
        }
        else
        {
            var list = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
            for (int index = 0; index < target.Steps.Count; index++)
            {
                int stepIndex = index;
                var step = target.Steps[index];

                var row = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 5, 6, 5),
                    Margin = new Thickness(0, 0, 0, 4),
                    BorderThickness = new Thickness(1),
                };
                row.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
                row.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeBrush");

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var number = Ui.MakeText((index + 1).ToString("00", CultureInfo.InvariantCulture), 11.5, "TextTertiaryBrush");
                number.FontFamily = (FontFamily)FindResource("MonoFontFamily");
                number.VerticalAlignment = VerticalAlignment.Center;
                grid.Children.Add(number);

                var arrow = Ui.MakeText(step.Down ? "↓" : "↑", 14, step.Down ? "AccentTextBrush" : "TextTertiaryBrush", FontWeights.SemiBold);
                arrow.VerticalAlignment = VerticalAlignment.Center;
                arrow.HorizontalAlignment = HorizontalAlignment.Center;
                arrow.ToolTip = step.Down ? "按下" : "抬起";
                Grid.SetColumn(arrow, 1);
                grid.Children.Add(arrow);

                var label = Ui.MakeText(step.Label.Length > 0 ? step.Label : "Key", 13, "TextPrimaryBrush", FontWeights.SemiBold, trim: true);
                label.VerticalAlignment = VerticalAlignment.Center;
                label.Margin = new Thickness(2, 0, 8, 0);
                Grid.SetColumn(label, 2);
                grid.Children.Add(label);

                var delayWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var delayBox = MakeCommitBox(step.DelayMs.ToString(CultureInfo.InvariantCulture), 56, box => CommitStepDelay(target.Id, stepIndex, box), "延迟 0–60000 ms", "MonoFontFamily", maxLength: 5);
                delayBox.MinHeight = 28;
                delayBox.Padding = new Thickness(6, 2, 6, 2);
                delayBox.IsEnabled = !recording;
                delayWrap.Children.Add(delayBox);
                var ms = Ui.MakeText("ms", 11.5, "TextTertiaryBrush");
                ms.VerticalAlignment = VerticalAlignment.Center;
                ms.Margin = new Thickness(4, 0, 0, 0);
                delayWrap.Children.Add(ms);
                Grid.SetColumn(delayWrap, 3);
                grid.Children.Add(delayWrap);

                var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                tools.Children.Add(IconAction("\uE70E", "上移", stepIndex == 0 || recording, () => MoveStep(target.Id, stepIndex, -1)));
                tools.Children.Add(IconAction("\uE70D", "下移", stepIndex == target.Steps.Count - 1 || recording, () => MoveStep(target.Id, stepIndex, 1)));
                tools.Children.Add(IconAction("\uE74D", "删除", recording, () => RemoveStep(target.Id, stepIndex)));
                Grid.SetColumn(tools, 4);
                grid.Children.Add(tools);

                row.Child = grid;
                list.Children.Add(row);
            }

            MacroEditorPanel.Children.Add(list);
        }

        // 手动添加 / 录制提示
        if (recording)
        {
            var recHint = Ui.MakeText("录制中 · 按 Esc 停止", 12, "AccentTextBrush", wrap: true);
            recHint.Margin = new Thickness(0, 4, 0, 0);
            MacroEditorPanel.Children.Add(recHint);
        }
        else
        {
            var divider = new Border { Height = 1, Margin = new Thickness(0, 4, 0, 10) };
            divider.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
            MacroEditorPanel.Children.Add(divider);

            var addTitle = Ui.MakeText("手动添加", 12.5, "TextSecondaryBrush", FontWeights.SemiBold);
            addTitle.Margin = new Thickness(0, 0, 0, 6);
            MacroEditorPanel.Children.Add(addTitle);

            var addRow = new WrapPanel();
            var keyLabel = Ui.MakeText("按键", 12, "TextTertiaryBrush");
            keyLabel.VerticalAlignment = VerticalAlignment.Center;
            keyLabel.Margin = new Thickness(0, 0, 6, 6);
            addRow.Children.Add(keyLabel);

            var keyBox = new TextBox
            {
                Width = 92,
                Text = _addStepLabel,
                MinHeight = 30,
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 0, 12, 6),
                ToolTip = "按键名，如 A、5、F5、Enter",
            };
            keyBox.TextChanged += (_, _) =>
            {
                if (!_suppress)
                {
                    _addStepLabel = keyBox.Text;
                }
            };
            addRow.Children.Add(keyBox);

            var dirLabel = Ui.MakeText("方向", 12, "TextTertiaryBrush");
            dirLabel.VerticalAlignment = VerticalAlignment.Center;
            dirLabel.Margin = new Thickness(0, 0, 6, 6);
            addRow.Children.Add(dirLabel);
            addRow.Children.Add(Ui.MakePill("按下 ↓", "Jzm7AddStepDir", _addStepDown, (_, _) =>
            {
                if (!_suppress)
                {
                    _addStepDown = true;
                }
            }));
            addRow.Children.Add(Ui.MakePill("抬起 ↑", "Jzm7AddStepDir", !_addStepDown, (_, _) =>
            {
                if (!_suppress)
                {
                    _addStepDown = false;
                }
            }));

            var delayLabel = Ui.MakeText("延迟", 12, "TextTertiaryBrush");
            delayLabel.VerticalAlignment = VerticalAlignment.Center;
            delayLabel.Margin = new Thickness(4, 0, 6, 6);
            addRow.Children.Add(delayLabel);

            var delayInput = new TextBox
            {
                Width = 62,
                Text = _addStepDelay,
                MinHeight = 30,
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 0, 4, 6),
                ToolTip = "延迟 0–60000 ms",
            };
            delayInput.TextChanged += (_, _) =>
            {
                if (!_suppress)
                {
                    _addStepDelay = delayInput.Text;
                }
            };
            addRow.Children.Add(delayInput);

            var msLabel = Ui.MakeText("ms", 11.5, "TextTertiaryBrush");
            msLabel.VerticalAlignment = VerticalAlignment.Center;
            msLabel.Margin = new Thickness(0, 0, 12, 6);
            addRow.Children.Add(msLabel);

            var addButton = Ui.MakeButton("添加", "SecondaryButtonStyle", (_, _) =>
            {
                if (!_suppress)
                {
                    TryAddStep(target.Id);
                }
            }, "追加到宏末尾");
            addButton.Margin = new Thickness(0, 0, 0, 6);
            addRow.Children.Add(addButton);
            MacroEditorPanel.Children.Add(addRow);

            if (!string.IsNullOrEmpty(_addStepError))
            {
                var errorBlock = Ui.MakeText(_addStepError, 11.5, "ErrorTextBrush", wrap: true);
                errorBlock.Margin = new Thickness(0, 2, 0, 0);
                MacroEditorPanel.Children.Add(errorBlock);
            }
        }
    }

    private void CommitMacroTitle(string macroId, TextBox box)
    {
        string title = box.Text.Trim();
        if (title.Length == 0)
        {
            ScheduleRender();
            return;
        }

        UpdateProfileQuiet(current =>
        {
            var item = current.Macros.FirstOrDefault(candidate => candidate.Id == macroId);
            if (item != null)
            {
                item.Title = Jzm7Json.Slice(title, 40);
            }

            return current;
        });
        ScheduleRender();
    }

    private void CommitMacroLoop(string macroId, TextBox box)
    {
        if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            ScheduleRender();
            return;
        }

        int value = Math.Max(0, Math.Min(0xffff, parsed));
        UpdateProfileQuiet(current =>
        {
            var item = current.Macros.FirstOrDefault(candidate => candidate.Id == macroId);
            if (item != null)
            {
                item.LoopCount = value;
            }

            return current;
        });
        ScheduleRender();
    }

    private void CommitStepDelay(string macroId, int stepIndex, TextBox box)
    {
        if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            ScheduleRender();
            return;
        }

        int value = Math.Max(0, Math.Min(60000, parsed));
        UpdateProfileQuiet(current =>
        {
            var item = current.Macros.FirstOrDefault(candidate => candidate.Id == macroId);
            if (item != null && stepIndex < item.Steps.Count)
            {
                item.Steps[stepIndex].DelayMs = value;
            }

            return current;
        });
        ScheduleRender();
    }

    private void MoveStep(string macroId, int stepIndex, int delta)
    {
        int targetIndex = stepIndex + delta;
        if (targetIndex < 0)
        {
            return;
        }

        bool moved = false;
        UpdateProfileQuiet(current =>
        {
            var item = current.Macros.FirstOrDefault(candidate => candidate.Id == macroId);
            if (item != null && stepIndex < item.Steps.Count && targetIndex < item.Steps.Count)
            {
                (item.Steps[stepIndex], item.Steps[targetIndex]) = (item.Steps[targetIndex], item.Steps[stepIndex]);
                moved = true;
            }

            return current;
        });
        if (moved)
        {
            RenderAll();
        }
    }

    private void RemoveStep(string macroId, int stepIndex)
    {
        UpdateProfileQuiet(current =>
        {
            var item = current.Macros.FirstOrDefault(candidate => candidate.Id == macroId);
            if (item != null && stepIndex < item.Steps.Count)
            {
                item.Steps.RemoveAt(stepIndex);
            }

            return current;
        });
        RenderAll();
    }

    private void TryAddStep(string macroId)
    {
        if (_state == null)
        {
            return;
        }

        var profile = ActiveProfile;
        var macro = profile.Macros.FirstOrDefault(candidate => candidate.Id == macroId);
        if (macro == null)
        {
            return;
        }

        if (macro.Steps.Count >= 500)
        {
            _addStepError = "最多 500 步";
            _context.Log.Warn("添加宏步骤校验失败", new { profileId = profile.Id, macroId, reason = _addStepError });
            RenderAll();
            return;
        }

        string label = (_addStepLabel ?? "").Trim();
        if (label.Length == 0)
        {
            _addStepError = "请填写按键名";
            _context.Log.Warn("添加宏步骤校验失败", new { profileId = profile.Id, macroId, reason = _addStepError });
            RenderAll();
            return;
        }

        int keyCode = KeyboardMap.WindowsKeyCodeFromLabel(label);
        if (keyCode == 0 || !KeyboardMap.IsSupportedMacroKey(keyCode))
        {
            _addStepError = $"无法识别按键「{label}」";
            _context.Log.Warn("添加宏步骤校验失败", new { profileId = profile.Id, macroId, reason = _addStepError, label });
            RenderAll();
            return;
        }

        if (!int.TryParse((_addStepDelay ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var delay) || delay < 0 || delay > 60000)
        {
            _addStepError = "延迟需为 0–60000 ms";
            _context.Log.Warn("添加宏步骤校验失败", new { profileId = profile.Id, macroId, reason = _addStepError, label });
            RenderAll();
            return;
        }

        _addStepError = null;
        var step = new MacroStep { DelayMs = delay, Down = _addStepDown, Label = label, WindowsKeyCode = keyCode };
        UpdateProfileAndRender(current =>
        {
            var item = current.Macros.FirstOrDefault(candidate => candidate.Id == macroId);
            if (item != null && item.Steps.Count < 500)
            {
                item.Steps.Add(step);
            }

            return current;
        });
    }

    private Button IconAction(string glyph, string toolTip, bool disabled, Action onClick)
    {
        var button = new Button
        {
            Content = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)FindResource("IconFontFamily"),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Width = 28,
            Height = 26,
            MinHeight = 26,
            Padding = new Thickness(0),
            IsEnabled = !disabled,
            ToolTip = toolTip,
            Margin = new Thickness(2, 0, 0, 0),
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, "SubtleButtonStyle");
        button.Click += (_, _) =>
        {
            if (!_suppress)
            {
                onClick();
            }
        };
        return button;
    }

    // ================================================================== 录制与按键录入

    private void StartRecording(string macroId)
    {
        if (_state == null)
        {
            return;
        }

        var profile = ActiveProfile;
        if (!profile.Macros.Any(item => item.Id == macroId))
        {
            return;
        }

        _selectedMacroId = macroId;
        _captureBinding = null;
        _recording = true;
        _recordClock.Restart();
        _lastStepAt = 0;
        _addStepError = null;
        _lastResult = null;
        RenderAll();
    }

    private void StopRecording(bool silent = false)
    {
        if (!_recording)
        {
            return;
        }

        _recording = false;
        _recordClock.Stop();
        if (!silent)
        {
            RenderAll();
        }
    }

    private void RecordKeyStep(KeyboardEventData data, bool down)
    {
        if (_state == null)
        {
            return;
        }

        var profile = ActiveProfile;
        var target = profile.Macros.FirstOrDefault(item => item.Id == _selectedMacroId) ?? profile.Macros.FirstOrDefault();
        if (target == null)
        {
            _recording = false;
            _recordClock.Stop();
            RenderAll();
            return;
        }

        if (target.Steps.Count >= 500)
        {
            RecordStopWithNotice("最多 500 步，已停止录制");
            return;
        }

        var key = KeyboardMap.KeyFromKeyboardEvent(data);
        double now = _recordClock.Elapsed.TotalMilliseconds;
        int delay = (int)Math.Max(0, Math.Round(now - _lastStepAt, MidpointRounding.AwayFromZero));
        _lastStepAt = now;
        var step = new MacroStep { DelayMs = Math.Clamp(delay, 0, 60000), Down = down, Label = key.Label, WindowsKeyCode = key.WindowsKeyCode };

        _selectedMacroId = target.Id;
        UpdateProfileQuiet(current =>
        {
            var item = current.Macros.FirstOrDefault(candidate => candidate.Id == target.Id);
            if (item != null && item.Steps.Count < 500)
            {
                item.Steps.Add(step);
            }

            return current;
        });
        RenderAll();
    }

    private void RecordStopWithNotice(string message)
    {
        _recording = false;
        _recordClock.Stop();
        _context.Notify(message, NotificationLevel.Warning);
        RenderAll();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_captureBinding != null)
        {
            e.Handled = true;
            if (WpfKeyboard.ResolveKey(e) == Key.Escape)
            {
                _captureBinding = null;
                RenderAll();
                return;
            }

            var binding = KeyboardMap.BindingFromKeyboardEvent(WpfKeyboard.FromKeyEvent(e));
            if (binding == null)
            {
                return;
            }

            string target = _captureBinding;
            _captureBinding = null;
            UpdateBindingQuiet(target, item =>
            {
                item.Code = binding.Code;
                item.Title = binding.Title;
                item.MacroId = "";
            });
            _lastResult = null;
            RenderAll();
            return;
        }

        if (_recording)
        {
            e.Handled = true;
            if (WpfKeyboard.ResolveKey(e) == Key.Escape)
            {
                StopRecording();
                return;
            }

            RecordKeyStep(WpfKeyboard.FromKeyEvent(e), down: true);
        }
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (_captureBinding != null)
        {
            e.Handled = true;
            return;
        }

        if (_recording)
        {
            e.Handled = true;
            if (WpfKeyboard.ResolveKey(e) == Key.Escape)
            {
                return;
            }

            RecordKeyStep(WpfKeyboard.FromKeyEvent(e), down: false);
        }
    }

    private void UpdateKeyboardHook()
    {
        bool want = _recording || _captureBinding != null;
        if (want == _keyboardHooked)
        {
            return;
        }

        if (want)
        {
            var window = Window.GetWindow(this);
            if (window == null)
            {
                return;
            }

            window.PreviewKeyDown += Window_PreviewKeyDown;
            window.PreviewKeyUp += Window_PreviewKeyUp;
            _hookedWindow = window;
            _keyboardHooked = true;
        }
        else
        {
            if (_hookedWindow != null)
            {
                _hookedWindow.PreviewKeyDown -= Window_PreviewKeyDown;
                _hookedWindow.PreviewKeyUp -= Window_PreviewKeyUp;
            }

            _hookedWindow = null;
            _keyboardHooked = false;
        }
    }

    // ================================================================== 宏的新建 / 删除（与保存基线联动）

    private async void AddMacro_Click(object sender, RoutedEventArgs e)
    {
        if (_state == null || _savedState == null || _busy)
        {
            return;
        }

        string profileId = _state.ActiveProfileId;
        var savedProfile = _savedState.FindProfile(profileId);
        if (savedProfile == null || savedProfile.Macros.Count >= 100)
        {
            return;
        }

        if (_state.MacrosCount() >= 100)
        {
            _context.Log.Warn("新建宏失败：宏数量已达上限", new { profileId });
            _context.Notify("最多 100 个宏", NotificationLevel.Warning);
            return;
        }

        var macro = new MouseMacro
        {
            Id = Jzm7Json.NowMs().ToString(CultureInfo.InvariantCulture),
            Title = "新宏",
            Steps = new List<MacroStep>(),
            LoopCount = 0,
        };

        var savedProfileWithMacro = savedProfile.Clone();
        savedProfileWithMacro.Macros.Add(macro.Clone());

        StopRecording(silent: true);
        _captureBinding = null;
        _addStepError = null;
        _selectedMacroId = macro.Id;
        _lastResult = null;

        _state = ProfileState.AddMacroToProfile(_state, profileId, macro);
        _savedState = ProfileState.AddMacroToProfile(_savedState, profileId, macro);
        RenderAll();

        try
        {
            if (_service != null)
            {
                await _service.SaveProfileAsync(savedProfileWithMacro);
            }
        }
        catch (Exception error)
        {
            _context.Log.Error("保存 JZM7 宏配置失败", error, new { profileId, macroId = macro.Id });
            _savedState = ProfileState.RestoreSavedProfileIfUnchanged(_savedState, savedProfileWithMacro, savedProfile);
            _lastResult = (error.Message, NotificationLevel.Error);
            _context.Notify(error.Message, NotificationLevel.Error);
            RenderAll();
        }
    }

    // ================================================================== 底部应用栏与写入

    private void RenderBar()
    {
        bool ready = _state != null && _savedState != null;
        if (!ready)
        {
            BarHeadline.Text = _loadError != null ? "无法读取配置" : "正在读取配置…";
            BarHeadline.SetResourceReference(TextBlock.ForegroundProperty, _loadError != null ? "ErrorTextBrush" : "TextSecondaryBrush");
            BarDetail.Text = "";
            ApplyButton.IsEnabled = false;
            ApplyButton.Content = "应用到设备";
            RevertButton.IsEnabled = false;
            RevertButton.Visibility = Visibility.Collapsed;
            return;
        }

        var profile = ActiveProfile;
        bool dirty = ProfileState.IsStateDirty(_state, _savedState);
        var errors = Jzm7Protocol.ValidateProfileForApply(profile);

        ApplyButton.Content = _busy ? "正在写入…" : "应用到设备";
        ApplyButton.IsEnabled = !_busy && !_deviceBusy && _device.Connected && errors.Count == 0;
        RevertButton.IsEnabled = !_busy && dirty;
        RevertButton.Visibility = dirty || _recording || _captureBinding != null ? Visibility.Visible : Visibility.Collapsed;

        string headline;
        string detail;
        string headlineBrush;

        if (_busy)
        {
            headline = "正在写入…";
            detail = "请勿断开接收器";
            headlineBrush = "TextPrimaryBrush";
        }
        else if (errors.Count > 0)
        {
            headline = errors[0];
            detail = errors.Count > 1 ? $"另有 {errors.Count - 1} 项" : "";
            headlineBrush = "ErrorTextBrush";
        }
        else if (_lastResult != null)
        {
            headline = _lastResult.Value.Message;
            detail = _lastResult.Value.Level == NotificationLevel.Success ? "已同步" : "";
            headlineBrush = _lastResult.Value.Level == NotificationLevel.Success ? "SuccessTextBrush" : "ErrorTextBrush";
        }
        else if (dirty && !_device.Connected)
        {
            headline = "有未应用的改动";
            detail = "连接设备后应用";
            headlineBrush = "WarningTextBrush";
        }
        else if (dirty)
        {
            headline = $"有未应用的改动 · {profile.Name}";
            detail = "";
            headlineBrush = "WarningTextBrush";
        }
        else if (!_device.Connected)
        {
            headline = "未连接";
            detail = "";
            headlineBrush = "TextSecondaryBrush";
        }
        else
        {
            headline = "已同步";
            detail = "";
            headlineBrush = "TextSecondaryBrush";
        }

        BarHeadline.Text = headline;
        BarHeadline.SetResourceReference(TextBlock.ForegroundProperty, headlineBrush);
        BarDetail.Text = detail;
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_service == null || _state == null || _savedState == null || _busy || _deviceBusy)
        {
            return;
        }

        var profile = ActiveProfile;
        var errors = Jzm7Protocol.ValidateProfileForApply(profile);
        if (errors.Count > 0)
        {
            _context.Log.Warn("JZM7 配置校验未通过，无法应用", new { profileId = profile.Id, profileName = profile.Name, errors });
            _lastResult = (string.Join("\n", errors), NotificationLevel.Error);
            RenderAll();
            return;
        }

        if (!_device.Connected)
        {
            return;
        }

        StopRecording(silent: true);
        _captureBinding = null;
        _addStepError = null;

        var owner = Window.GetWindow(this);
        var confirm = MessageBox.Show(
            owner,
            $"将「{profile.Name}」写入鼠标？\n\n写入过程中请勿拔出接收器。",
            "写入鼠标",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        _busy = true;
        _lastResult = null;
        RenderAll();

        var appliedProfile = profile.Clone();
        try
        {
            var result = await _service.ApplyProfileAsync(appliedProfile);
            _savedState = ProfileState.MarkProfileApplied(_savedState, appliedProfile);
            _lastResult = (result.Message, NotificationLevel.Success);
            _context.Log.Info("应用 JZM7 配置成功", new
            {
                profileId = appliedProfile.Id,
                profileName = appliedProfile.Name,
                device = _device.Product,
                commandCount = result.CommandCount,
                message = result.Message,
            });
            _context.Notify(_lastResult.Value.Message, NotificationLevel.Success);
        }
        catch (Exception error)
        {
            _context.Log.Error("应用 JZM7 配置失败", error, new
            {
                profileId = appliedProfile.Id,
                profileName = appliedProfile.Name,
                device = _device.Product,
            });
            _lastResult = (error.Message, NotificationLevel.Error);
            _context.Notify(error.Message, NotificationLevel.Error);
        }

        // 无论成功失败都重新读取一次设备状态（失败时保留上次结果消息）
        try
        {
            var refresh = await _service.RefreshDeviceAsync(_selectedDeviceId);
            ApplyRefreshResult(refresh);
        }
        catch
        {
            // 状态刷新失败不影响写入结果
        }

        _busy = false;
        RenderAll();
    }

    private void Revert_Click(object sender, RoutedEventArgs e)
    {
        if (_state == null || _savedState == null || _busy)
        {
            return;
        }

        StopRecording(silent: true);
        _captureBinding = null;
        _addStepError = null;
        _state = ProfileState.CancelCurrentProfileChanges(_state, _savedState);
        _lastResult = null;
        _context.Notify("已还原", NotificationLevel.Info);
        RenderAll();
    }

    // ================================================================== 输入框（失焦/回车提交）

    private TextBox MakeCommitBox(
        string text,
        double width,
        Action<TextBox> commit,
        string? toolTip = null,
        string? fontFamilyKey = null,
        int maxLength = 0)
    {
        var box = new TextBox
        {
            Text = text,
            Width = width,
            MinHeight = 30,
            Padding = new Thickness(8, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (fontFamilyKey != null)
        {
            box.SetResourceReference(TextBlock.FontFamilyProperty, fontFamilyKey);
        }

        if (maxLength > 0)
        {
            box.MaxLength = maxLength;
        }

        if (toolTip != null)
        {
            box.ToolTip = toolTip;
        }

        box.LostFocus += (_, _) =>
        {
            if (_suppress)
            {
                return;
            }

            _suppress = true;
            try
            {
                commit(box);
            }
            finally
            {
                _suppress = false;
            }
        };
        box.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                args.Handled = true;
                if (_suppress)
                {
                    return;
                }

                _suppress = true;
                try
                {
                    commit(box);
                }
                finally
                {
                    _suppress = false;
                }
            }
            else if (args.Key == Key.Escape)
            {
                args.Handled = true;
                ScheduleRender();
            }
        };
        return box;
    }
}

internal static class MouseStateExtensions
{
    /// <summary>当前激活配置档案里的宏数量（越界时返回 0）。</summary>
    public static int MacrosCount(this MouseState state)
        => state.FindProfile(state.ActiveProfileId)?.Macros.Count ?? 0;
}
