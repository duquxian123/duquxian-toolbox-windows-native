using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DuquxianToolbox.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;
using KeyBinding = DuquxianToolbox.Plugin.MouseTsg809.Models.KeyBinding;

namespace DuquxianToolbox.Plugin.MouseTsg809.Views;

/// <summary>
/// TSG809 鼠标驱动界面：设备状态卡 + 概览 / 配置 / 按键映射 / 宏 四个分区 + 固定底部应用栏。
/// 界面只负责交互与呈现；协议、校验、读回验证、存储全部在 Core 中。
/// 本文件：状态字段、生命周期、设备操作（刷新 / 读取 / 写入 / 恢复）与草稿暂存。
/// </summary>
public partial class Tsg809View : UserControl
{
    private const int MaxViolationLines = 4;

    private enum Busy
    {
        None,
        Load,
        Apply,
        Refresh,
        Read,
        Restore,
    }

    private enum ResultKind
    {
        Info,
        Success,
        Error,
    }

    [Flags]
    private enum EditScope
    {
        None = 0,
        Config = 1,
        Bindings = 2,
        MacroList = 4,
        MacroEditor = 8,
        MacroTitle = 16,
    }

    private sealed record OperationResult(ResultKind Kind, string Title, string Message, string? Code)
    {
        public bool AutoDismiss => ResultBannerAutoHide.Applies(Kind == ResultKind.Success, Title);
    }

    private sealed record PendingSave(MouseProfile Profile, string Serialized);

    private readonly IToolContext _context;

    private Tsg809Service? _service;
    private MouseState? _state;
    private string? _persistedJson;
    private MouseProfile? _persistedProfile;
    private MouseProfile? _deviceBaseline;
    private MouseDeviceStatus _device = TsgHardware.CreateDisconnectedStatus(0);
    private List<MouseDeviceCandidate> _devices = [];
    private string? _selectedDeviceId;
    private string? _deviceError;
    private string? _loadError;
    private string? _saveError;
    private List<string> _errors = [];
    private Busy _busy = Busy.None;
    private bool _loaded;
    private bool _suppress;
    private string _selectedTab = "overview";
    private OperationResult? _lastResult;
    // 「写入成功」结果提示条：10 秒无操作自动关闭；鼠标悬停在提示条上时暂停，移开后重新计时。
    private readonly DispatcherTimer _resultAutoHideTimer;
    private bool _resultBannerHovered;

    // 草稿自动暂存（500ms 防抖；失败后 3 秒重试）
    private DispatcherTimer? _saveTimer;
    private DispatcherTimer? _retryTimer;
    private int _saveSeq;
    private PendingSave? _pendingSave;
    private string? _lastFailureToastSerialized;

    private Window? _hookedWindow;

    public Tsg809View(IToolContext context)
    {
        _context = context;
        InitializeComponent();
        _resultAutoHideTimer = new DispatcherTimer { Interval = ResultBannerAutoHide.Delay };
        _resultAutoHideTimer.Tick += ResultAutoHideTimer_Tick;
        ResultBanner.MouseEnter += ResultBanner_MouseEnter;
        ResultBanner.MouseLeave += ResultBanner_MouseLeave;
    }

    // ================================================================== 状态辅助

    private MouseProfile? Profile => _state?.Profile;

    private static string SerializeState(MouseState state) => TsgJson.Serialize(state);

    private bool IsDirty => _state is not null && SerializeState(_state) != _persistedJson;

    private Tsg809Model Model => _device.Model;

    private bool ModelKnown => Model is Tsg809Model.M3311 or Tsg809Model.M3395;

    private bool Connected => _device.Connected;

    private bool CanRead => Connected && ModelKnown;

    private bool CanWrite => Connected && ModelKnown;

    private bool CanEdit => _busy == Busy.None && _state is not null && _loadError is null;

    private bool HasUnappliedChanges => Profile is not null && _deviceBaseline is not null
        && !TsgMacroUtils.ProfileCoreEqual(Profile, _deviceBaseline);

    /// <summary>用于“已修改”标记的参照：优先设备基线，没有基线时退回到上一次本地保存的草稿。</summary>
    private MouseProfile? MarkerBaseline => _deviceBaseline ?? _persistedProfile;

    private int MaxDpiLimit => Model == Tsg809Model.M3311 ? TsgMacroUtils.DpiMax3311 : TsgMacroUtils.DpiMax;

    private void Revalidate()
    {
        _errors = Profile is null ? [] : TsgMacroUtils.ValidateProfile(Profile, Model);
    }

    private static Dictionary<string, object?> DescribeConfigData(Tsg809Config config) => new()
    {
        ["sleepMinutes"] = config.SleepMinutes,
        ["wakeupMode"] = config.WakeupMode,
        ["rawWakeupFlags"] = config.RawWakeupFlags,
        ["rawHighspeedFlags"] = config.RawHighspeedFlags,
        ["lightMode"] = config.LightMode,
        ["reportRateIndex"] = config.ReportRateIndex,
        ["dpiLevels"] = config.DpiLevels.ToArray(),
    };

    private static Dictionary<string, object?> DescribeStatusData(MouseDeviceStatus status)
    {
        var raw = status.RawConfig;
        return new()
        {
            ["connected"] = status.Connected,
            ["model"] = status.Model.ToModelString(),
            ["battery"] = status.Battery,
            ["charging"] = status.Charging,
            ["firmware"] = status.Firmware,
            ["rawSleepByte"] = raw.Count > 52 ? raw[52] : (int?)null,
            ["rawWakeByte"] = raw.Count > 54 ? raw[54] : (int?)null,
            ["rawConfigHex"] = raw.Count > 0 ? Convert.ToHexString(raw.Select(value => (byte)value).ToArray()) : "",
        };
    }

    private void OnServiceLog(string message, Exception? error)
    {
        if (error is not null)
        {
            _context.Log.Error(message, error);
        }
        else
        {
            _context.Log.Info(message);
        }
    }

    private bool Confirm(string message)
    {
        var owner = Window.GetWindow(this);
        var result = owner is not null
            ? MessageBox.Show(owner, message, "TSG809鼠标驱动", MessageBoxButton.OKCancel, MessageBoxImage.Question)
            : MessageBox.Show(message, "TSG809鼠标驱动", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        return result == MessageBoxResult.OK;
    }

    private void SetResult(ResultKind kind, string title, string message, string? code = null)
    {
        _resultAutoHideTimer.Stop();
        _lastResult = new OperationResult(kind, title, message, code);
        RenderResultBanner();
        if (_lastResult.AutoDismiss && !_resultBannerHovered)
        {
            StartResultAutoHideTimer();
        }
    }

    private void StartResultAutoHideTimer()
    {
        _resultAutoHideTimer.Stop();
        _resultAutoHideTimer.Start();
    }

    private void ResultAutoHideTimer_Tick(object? sender, EventArgs e)
    {
        _resultAutoHideTimer.Stop();
        if (_lastResult is not { AutoDismiss: true } || _resultBannerHovered)
        {
            return;
        }

        _lastResult = null;
        RenderResultBanner();
    }

    private void ResultBanner_MouseEnter(object sender, MouseEventArgs e)
    {
        _resultBannerHovered = true;
        _resultAutoHideTimer.Stop();
    }

    private void ResultBanner_MouseLeave(object sender, MouseEventArgs e)
    {
        _resultBannerHovered = false;
        if (_lastResult is { AutoDismiss: true } && ResultBanner.Visibility == Visibility.Visible)
        {
            StartResultAutoHideTimer();
        }
    }

    private async Task RunUiAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception error)
        {
            _context.Log.Error("界面操作未完成", error);
            SetResult(ResultKind.Error, "操作未完成", error.Message);
            _context.Notify(error.Message, NotificationLevel.Error);
        }
    }

    // ================================================================== 生命周期

    private async void View_Loaded(object sender, RoutedEventArgs e)
    {
        AttachWindowHook();
        if (_loaded)
        {
            RenderAll();
            return;
        }

        _loaded = true;
        InitTimers();
        await RunUiAsync(LoadInitialAsync);
    }

    private void View_Unloaded(object sender, RoutedEventArgs e)
    {
        _capturingKeys = false;
        DetachWindowHook();
        _saveTimer?.Stop();
        _retryTimer?.Stop();
        _resultAutoHideTimer.Stop();
        _resultBannerHovered = false;
        if (_state is not null && _service is not null && IsDirty)
        {
            _ = FlushOnUnloadAsync(_state.Profile.Clone());
        }
    }

    private async Task FlushOnUnloadAsync(MouseProfile snapshot)
    {
        if (_service is null)
        {
            return;
        }

        try
        {
            var seq = ++_saveSeq;
            var saved = await _service.SaveProfileAsync(snapshot);
            if (seq == _saveSeq)
            {
                _persistedJson = SerializeState(saved);
                _persistedProfile = saved.Profile.Clone();
                _pendingSave = null;
            }
        }
        catch (Exception error)
        {
            // 卸载时的兜底保存失败不打断界面：下次编辑或打开时会重新暂存。
            _context.Log.Warn("卸载时兜底保存草稿失败", error: error);
        }
    }

    private void AttachWindowHook()
    {
        var window = Window.GetWindow(this);
        if (window is null || ReferenceEquals(window, _hookedWindow))
        {
            return;
        }

        DetachWindowHook();
        _hookedWindow = window;
        _hookedWindow.PreviewKeyDown += Window_PreviewKeyDown;
    }

    private void DetachWindowHook()
    {
        if (_hookedWindow is not null)
        {
            _hookedWindow.PreviewKeyDown -= Window_PreviewKeyDown;
            _hookedWindow = null;
        }
    }

    private void InitTimers()
    {
        if (_saveTimer is not null)
        {
            return;
        }

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _saveTimer.Tick += async (_, _) =>
        {
            _saveTimer!.Stop();
            if (_pendingSave is { } pending)
            {
                await PersistDraftAsync(pending.Profile, pending.Serialized);
            }
        };
        _retryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3000) };
        _retryTimer.Tick += async (_, _) =>
        {
            _retryTimer!.Stop();
            if (_saveTimer?.IsEnabled == true)
            {
                return;
            }

            if (_pendingSave is { } pending && pending.Serialized != _persistedJson)
            {
                await PersistDraftAsync(pending.Profile, pending.Serialized);
            }
        };
    }

    // ================================================================== 草稿保存

    private void CancelPendingSave()
    {
        _saveTimer?.Stop();
        _retryTimer?.Stop();
        _pendingSave = null;
        _saveSeq += 1;
    }

    private void ScheduleDraftSave()
    {
        if (_state is null || _service is null)
        {
            return;
        }

        var serialized = SerializeState(_state);
        if (serialized == _persistedJson)
        {
            _pendingSave = null;
            _saveTimer?.Stop();
            return;
        }

        _pendingSave = new PendingSave(_state.Profile.Clone(), serialized);
        _saveTimer?.Stop();
        _saveTimer?.Start();
    }

    private async Task PersistDraftAsync(MouseProfile draft, string serialized)
    {
        if (_service is null)
        {
            return;
        }

        _retryTimer?.Stop();
        var seq = ++_saveSeq;
        try
        {
            var saved = await _service.SaveProfileAsync(draft);
            if (!_loaded || seq != _saveSeq)
            {
                return;
            }

            _lastFailureToastSerialized = null;
            _saveError = null;
            _persistedJson = SerializeState(saved);
            _persistedProfile = saved.Profile.Clone();
            if (_pendingSave is { } pending && pending.Serialized == serialized)
            {
                _pendingSave = null;
            }

            OnSaveStateChanged();
        }
        catch (Exception error)
        {
            if (!_loaded || seq != _saveSeq)
            {
                return;
            }

            _saveError = error.Message;
            if (_lastFailureToastSerialized != serialized)
            {
                _lastFailureToastSerialized = serialized;
                _context.Log.Warn("草稿自动暂存失败", error: error);
                _context.Notify($"草稿自动暂存失败：{error.Message}", NotificationLevel.Error);
            }

            if (_pendingSave is not null && _pendingSave.Serialized != _persistedJson)
            {
                _retryTimer?.Start();
            }

            OnSaveStateChanged();
        }
    }

    /// <summary>草稿暂存成功/失败后只刷新状态类区域，不重建正在编辑的控件（避免打断输入）。</summary>
    private void OnSaveStateChanged()
    {
        if (!_loaded)
        {
            return;
        }

        RenderBottomBar();
        if (_selectedTab == "overview")
        {
            RenderOverview();
        }
    }

    /// <summary>立即把当前草稿写入本地（含尚未等到防抖的宏），失败则提示并返回 false。</summary>
    private async Task<bool> FlushDraftAsync(MouseProfile current)
    {
        if (_service is null)
        {
            return false;
        }

        _saveTimer?.Stop();
        _retryTimer?.Stop();
        var serialized = SerializeState(new MouseState { Version = 1, Profile = current });
        var seq = ++_saveSeq;
        try
        {
            var saved = await _service.SaveProfileAsync(current);
            if (seq == _saveSeq)
            {
                _lastFailureToastSerialized = null;
                _saveError = null;
                _persistedJson = SerializeState(saved);
                _persistedProfile = saved.Profile.Clone();
                _pendingSave = null;
            }

            return true;
        }
        catch (Exception error)
        {
            if (seq == _saveSeq)
            {
                _saveError = error.Message;
                _context.Log.Warn("草稿暂存失败", error: error);
                _context.Notify($"草稿暂存失败：{error.Message}", NotificationLevel.Error);
                if (_pendingSave is null && serialized != _persistedJson)
                {
                    _pendingSave = new PendingSave(current.Clone(), serialized);
                }

                if (_pendingSave is not null && _pendingSave.Serialized != _persistedJson)
                {
                    _retryTimer?.Start();
                }
            }

            return false;
        }
    }

    // ================================================================== 加载与设备刷新

    private async Task LoadInitialAsync()
    {
        _busy = Busy.Load;
        _loadError = null;
        RenderAll();

        var dataDirectory = _context.DataDirectory;
        _context.Log.Info("开始加载 TSG809 配置", new { dataDirectory });
        try
        {
            _service = await Task.Run(() => Tsg809Service.CreateAsync(dataDirectory, log: OnServiceLog));
            _state = _service.GetState();
            _persistedJson = SerializeState(_state);
            _persistedProfile = _state.Profile.Clone();
            _deviceBaseline = null;
            _selectedMacroId = _state.Profile.Macros.FirstOrDefault()?.Id;
            _loadError = null;
            _context.Log.Info("本地配置加载成功", new
            {
                profileId = _state.Profile.Id,
                sleepMinutes = _state.Profile.Config.SleepMinutes,
                wakeupMode = _state.Profile.Config.WakeupMode,
                rawWakeupFlags = _state.Profile.Config.RawWakeupFlags,
                bindingsCount = _state.Profile.Bindings.Count,
                macrosCount = _state.Profile.Macros.Count,
            });
        }
        catch (Exception error)
        {
            _service = null;
            _state = null;
            _loadError = error.Message;
            _busy = Busy.None;
            _context.Log.Error("加载本地配置失败", error, new { dataDirectory });
            RenderAll();
            _context.Notify($"读取本地配置失败：{error.Message}", NotificationLevel.Error);
            return;
        }

        Revalidate();
        _busy = Busy.None;
        RenderAll();

        await RefreshDeviceCoreAsync(notifyOnError: false, refreshBaseline: false);
        if (Connected && ModelKnown)
        {
            await RefreshBaselineAsync();
        }

        _busy = Busy.None;
        RenderAll();
    }

    private async Task RefreshDeviceCoreAsync(bool notifyOnError, bool refreshBaseline)
    {
        if (_service is null)
        {
            return;
        }

        try
        {
            var devices = await _service.EnumerateAsync();
            _devices = devices;
            if (_selectedDeviceId is null || devices.All(device => device.Id != _selectedDeviceId))
            {
                _selectedDeviceId = devices.Count > 0 ? devices[0].Id : null;
            }

            if (_selectedDeviceId is null)
            {
                _device = TsgHardware.CreateDisconnectedStatus(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                _deviceError = null;
                _context.Log.Info("刷新设备状态：未检测到 TSG809 鼠标", new
                {
                    connected = false,
                    deviceCount = devices.Count,
                    deviceError = _deviceError,
                });
            }
            else
            {
                _device = await _service.RefreshDeviceAsync(_selectedDeviceId);
                _deviceError = null;
                var data = DescribeStatusData(_device);
                data["deviceCount"] = devices.Count;
                data["deviceError"] = _deviceError;
                _context.Log.Info("刷新设备状态", data);
            }
        }
        catch (Exception error)
        {
            _device = TsgHardware.CreateDisconnectedStatus(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            _deviceError = error.Message;
            _context.Log.Warn("刷新设备状态失败", new
            {
                deviceId = _selectedDeviceId,
                deviceError = _deviceError,
                notifyOnError,
            }, error);
            if (notifyOnError)
            {
                _context.Notify($"刷新设备失败：{error.Message}", NotificationLevel.Error);
            }
        }

        if (refreshBaseline)
        {
            if (Connected && ModelKnown)
            {
                await RefreshBaselineAsync();
            }
            else
            {
                _deviceBaseline = null;
            }
        }

        Revalidate();
    }

    private async Task<bool> RefreshBaselineAsync()
    {
        if (_service is null || string.IsNullOrEmpty(_selectedDeviceId))
        {
            return false;
        }

        try
        {
            _deviceBaseline = await _service.ReadDeviceProfileAsync(_selectedDeviceId);
            var data = DescribeConfigData(_deviceBaseline.Config);
            data["deviceId"] = _selectedDeviceId;
            data["bindingsCount"] = _deviceBaseline.Bindings.Count;
            data["macrosCount"] = _deviceBaseline.Macros.Count;
            _context.Log.Info("读取设备配置基线", data);
            return true;
        }
        catch (Exception error)
        {
            _context.Log.Warn("读取设备配置基线失败", new
            {
                deviceId = _selectedDeviceId,
                model = Model.ToModelString(),
            }, error);
            return false;
        }
    }

    // ================================================================== 事件：设备与底部操作

    private async void RetryLoad_Click(object sender, RoutedEventArgs e)
    {
        await RunUiAsync(async () =>
        {
            if (_busy != Busy.None)
            {
                return;
            }

            await LoadInitialAsync();
        });
    }

    private async void RefreshDevices_Click(object sender, RoutedEventArgs e)
    {
        await RunUiAsync(RefreshDeviceCommandAsync);
    }

    private async Task RefreshDeviceCommandAsync()
    {
        if (_service is null || _busy != Busy.None)
        {
            return;
        }

        _busy = Busy.Refresh;
        RenderAll();
        try
        {
            await RefreshDeviceCoreAsync(notifyOnError: true, refreshBaseline: true);
            if (_deviceError is null)
            {
                _context.Notify(Connected ? "设备已刷新" : "未检测到鼠标", NotificationLevel.Info);
            }
        }
        finally
        {
            _busy = Busy.None;
            RenderAll();
        }
    }

    private async void DevicePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress)
        {
            return;
        }

        // 下拉框里显示的是候选的 DisplayName 字符串；按索引映射回 _devices。
        if (DevicePicker.SelectedIndex >= 0
            && DevicePicker.SelectedIndex < _devices.Count
            && _devices[DevicePicker.SelectedIndex].Id != _selectedDeviceId)
        {
            _selectedDeviceId = _devices[DevicePicker.SelectedIndex].Id;
            _deviceError = null;
            await RunUiAsync(async () =>
            {
                if (_busy != Busy.None)
                {
                    return;
                }

                _busy = Busy.Refresh;
                RenderAll();
                try
                {
                    await RefreshDeviceCoreAsync(notifyOnError: true, refreshBaseline: true);
                }
                finally
                {
                    _busy = Busy.None;
                    RenderAll();
                }
            });
        }
    }

    private async void ReadDevice_Click(object sender, RoutedEventArgs e)
    {
        await RunUiAsync(async () =>
        {
            if (_service is null || _busy != Busy.None)
            {
                return;
            }

            if (!Connected)
            {
                // “连接 / 读取”：先扫描并读取状态；识别出 3311 / 3395 后接着读取配置。
                await RefreshDeviceCommandAsync();
                if (!Connected || !ModelKnown)
                {
                    return;
                }
            }

            await ReadFromDeviceCoreAsync();
        });
    }

    private async void ReadFromDevice_Click(object sender, RoutedEventArgs e)
    {
        await RunUiAsync(ReadFromDeviceCoreAsync);
    }

    private async Task ReadFromDeviceCoreAsync()
    {
        if (_service is null || Profile is null || _busy != Busy.None)
        {
            return;
        }

        if (!Connected)
        {
            SetResult(ResultKind.Error, "无法读取", "鼠标未连接，请先连接并刷新。");
            return;
        }

        if (!ModelKnown)
        {
            SetResult(ResultKind.Error, "无法读取", "型号未识别，无法读取。");
            return;
        }

        if ((HasUnappliedChanges || IsDirty)
            && !Confirm("读取会覆盖界面上的改动（宏保留本地内容），确定继续吗？"))
        {
            return;
        }

        _busy = Busy.Read;
        RenderAll();
        try
        {
            // 先把当前草稿（含尚未等到防抖落盘的宏）写入本地，读取设备时用最新本地宏与槽位 9 映射对齐。
            if (!await FlushDraftAsync(Profile))
            {
                return;
            }

            var next = await _service.ReadDeviceProfileAsync(_selectedDeviceId);
            _state = new MouseState { Version = 1, Profile = next.Clone() };
            _deviceBaseline = next.Clone();
            _selectedMacroId = next.Macros.FirstOrDefault()?.Id;
            _capturingKeys = false;
            Revalidate();
            var readData = DescribeConfigData(next.Config);
            readData["deviceId"] = _selectedDeviceId;
            readData["bindingsCount"] = next.Bindings.Count;
            readData["macrosCount"] = next.Macros.Count;
            _context.Log.Info("从鼠标读取配置", readData);

            // 读取结果直接作为本地草稿保存，避免后续自动暂存把旧草稿又写回去。
            CancelPendingSave();
            _pendingSave = new PendingSave(next.Clone(), SerializeState(_state));
            _saveTimer!.Start();

            SetResult(
                ResultKind.Success,
                "已读取设备配置",
                "DPI、灯光与按键已读取；宏保留本地内容。");
            _context.Notify("已读取设备配置", NotificationLevel.Success);
            await RefreshDeviceCoreAsync(notifyOnError: false, refreshBaseline: false);
        }
        catch (Exception error)
        {
            _context.Log.Error("从鼠标读取配置失败", error, new
            {
                deviceId = _selectedDeviceId,
                code = (error as Tsg809Exception)?.Code,
            });
            SetResult(ResultKind.Error, "读取失败", error.Message);
            _context.Notify($"读取失败：{error.Message}", NotificationLevel.Error);
            await RefreshDeviceCoreAsync(notifyOnError: false, refreshBaseline: false);
        }
        finally
        {
            _busy = Busy.None;
            RenderAll();
        }
    }

    private async void ApplyToDevice_Click(object sender, RoutedEventArgs e)
    {
        await RunUiAsync(ApplyToDeviceAsync);
    }

    private async Task ApplyToDeviceAsync()
    {
        if (_service is null || Profile is null || _busy != Busy.None)
        {
            return;
        }

        if (!Connected)
        {
            SetResult(ResultKind.Error, "无法写入", "鼠标未连接，请先连接并刷新。");
            return;
        }

        if (!ModelKnown)
        {
            SetResult(ResultKind.Error, "无法写入", "型号未识别，无法写入。");
            return;
        }

        Revalidate();
        if (_errors.Count > 0)
        {
            SetResult(ResultKind.Error, "请先修正配置", string.Join("\n", _errors.Take(MaxViolationLines + 1)));
            RenderAll();
            _context.Notify($"请先修正配置：{_errors[0]}", NotificationLevel.Error);
            return;
        }

        if (!Confirm("确定写入鼠标吗？\n\n将覆盖鼠标的配置、按键与宏，写入后读回校验，失败自动回滚。"))
        {
            return;
        }

        _busy = Busy.Apply;
        RenderAll();
        var snapshot = Profile.Clone();
        try
        {
            var configCommand = TsgProtocol.BuildConfigWriteCommand(snapshot.Config);
            var writeData = DescribeConfigData(snapshot.Config);
            writeData["deviceId"] = _selectedDeviceId;
            writeData["payloadHex"] = Convert.ToHexString(configCommand.Payload);
            writeData["sleepByte"] = (int)configCommand.Payload[52];
            writeData["wakeByte"] = (int)configCommand.Payload[54];
            writeData["bindingsCount"] = snapshot.Bindings.Count;
            writeData["macrosCount"] = snapshot.Macros.Count;
            _context.Log.Info("开始写入鼠标配置", writeData);

            var result = await _service.ApplyProfileAsync(snapshot, _selectedDeviceId);
            _context.Log.Info("写入鼠标成功（读回校验通过）", new
            {
                deviceId = _selectedDeviceId,
                commandCount = result.CommandCount,
                verified = result.Verified,
                message = result.Message,
            });

            // 主进程在应用成功后会把该配置同步到本地存储，重新读取以拿到规范化后的结果。
            MouseState persisted;
            try
            {
                persisted = _service.GetState();
            }
            catch
            {
                persisted = new MouseState { Version = 1, Profile = snapshot };
            }

            // 应用提交已覆盖本地存储：作废在途的自动暂存响应与计时器，随后只以本次提交为基线。
            CancelPendingSave();
            _lastFailureToastSerialized = null;
            _saveError = null;
            _persistedJson = SerializeState(persisted);
            _persistedProfile = persisted.Profile.Clone();
            _deviceBaseline = persisted.Profile.Clone();
            _state = new MouseState { Version = 1, Profile = persisted.Profile.Clone() };
            _selectedMacroId = _state.Profile.Macros.Any(macro => macro.Id == _selectedMacroId)
                ? _selectedMacroId
                : _state.Profile.Macros.FirstOrDefault()?.Id;
            Revalidate();

            SetResult(ResultKind.Success, "写入成功", result.Message);
            _context.Notify("写入成功，已读回校验", NotificationLevel.Success);
        }
        catch (Exception error)
        {
            var code = (error as Tsg809Exception)?.Code;
            var title = code == "apply-partial"
                ? "写入失败 · 部分写入"
                : code == "apply-rolled-back"
                    ? "写入失败 · 已回滚"
                    : error.Message.Contains("本地配置保存失败", StringComparison.Ordinal)
                        ? "已写入，本地保存失败"
                        : "写入失败";
            _context.Log.Error("写入鼠标配置失败", error, new
            {
                deviceId = _selectedDeviceId,
                code,
                title,
                message = error.Message,
            });
            SetResult(ResultKind.Error, title, error.Message, code);
            _context.Notify($"写入失败：{error.Message}", NotificationLevel.Error);
        }
        finally
        {
            await RefreshDeviceCoreAsync(notifyOnError: false, refreshBaseline: false);
            _busy = Busy.None;
            RenderAll();
        }
    }

    private async void RevertBaseline_Click(object sender, RoutedEventArgs e)
    {
        await RunUiAsync(async () =>
        {
            await Task.CompletedTask;
            RevertToBaseline();
        });
    }

    /// <summary>放弃尚未写入的改动：把配置与按键恢复为读取设备时的基线，宏保留当前本地内容。</summary>
    private void RevertToBaseline()
    {
        if (Profile is null || _deviceBaseline is null || !CanEdit)
        {
            return;
        }

        if (!HasUnappliedChanges && !IsDirty)
        {
            return;
        }

        if (!Confirm("放弃未写入的改动，恢复为设备基线吗？\n\n（宏保留当前本地内容）"))
        {
            return;
        }

        var current = Profile;
        var reverted = TsgMacroUtils.MergeCurrentMacrosIntoBaseline(_deviceBaseline, current.Macros);
        var macros = reverted.Macros;

        _state = new MouseState { Version = 1, Profile = reverted };
        _selectedMacroId = macros.Any(macro => macro.Id == _selectedMacroId)
            ? _selectedMacroId
            : macros.FirstOrDefault()?.Id;
        AfterEdit(EditScope.Config | EditScope.Bindings | EditScope.MacroList | EditScope.MacroEditor);
        SetResult(ResultKind.Info, "已恢复设备基线", "配置与按键已恢复为基线；宏保留本地内容。");
    }

    private async void RestoreDeviceBaseline_Click(object sender, RoutedEventArgs e)
    {
        await RunUiAsync(RestoreDeviceBaselineAsync);
    }

    /// <summary>
    /// 写入失败（apply-partial）后的补救：把设备配置与按键恢复为读取设备时的基线，并重新发送当前界面里的最新宏。
    /// 这里与“放弃改动恢复基线”一样先合并当前宏，避免把旧基线里改动前的旧宏写回鼠标。
    /// </summary>
    private async Task RestoreDeviceBaselineAsync()
    {
        if (_service is null || _deviceBaseline is null || Profile is null || _busy != Busy.None)
        {
            return;
        }

        if (!Connected || !ModelKnown)
        {
            SetResult(ResultKind.Error, "无法恢复基线", "鼠标未连接或型号未识别。");
            return;
        }

        var restoreProfile = TsgMacroUtils.MergeCurrentMacrosIntoBaseline(_deviceBaseline, Profile.Macros);
        if (!Confirm("把设备恢复为读取时的基线吗？\n\n设备里的宏会按当前最新宏重新发送。"))
        {
            return;
        }

        _busy = Busy.Restore;
        RenderAll();
        var restoreData = DescribeConfigData(restoreProfile.Config);
        restoreData["deviceId"] = _selectedDeviceId;
        restoreData["bindingsCount"] = restoreProfile.Bindings.Count;
        restoreData["macrosCount"] = restoreProfile.Macros.Count;
        try
        {
            _context.Log.Info("开始恢复设备基线", restoreData);
            var result = await _service.RestoreBaselineAsync(restoreProfile, _selectedDeviceId);
            var successData = DescribeConfigData(restoreProfile.Config);
            successData["deviceId"] = _selectedDeviceId;
            successData["commandCount"] = result.CommandCount;
            successData["verified"] = result.Verified;
            successData["message"] = result.Message;
            _context.Log.Info("设备基线恢复成功", successData);
            // 设备现在保存的是基线配置/按键 + 当前最新宏，同步基线以保持“已修改”标记准确。
            _deviceBaseline = restoreProfile.Clone();
            SetResult(ResultKind.Success, "设备基线已恢复", result.Message);
            _context.Notify("设备基线已恢复", NotificationLevel.Success);
        }
        catch (Exception error)
        {
            var code = (error as Tsg809Exception)?.Code;
            var errorData = DescribeConfigData(restoreProfile.Config);
            errorData["deviceId"] = _selectedDeviceId;
            errorData["code"] = code;
            errorData["message"] = error.Message;
            _context.Log.Error("恢复设备基线失败", error, errorData);
            SetResult(ResultKind.Error, "恢复基线失败", error.Message, code);
            _context.Notify($"恢复基线失败：{error.Message}", NotificationLevel.Error);
        }
        finally
        {
            await RefreshDeviceCoreAsync(notifyOnError: false, refreshBaseline: false);
            _busy = Busy.None;
            RenderAll();
        }
    }

    private void ResultClose_Click(object sender, RoutedEventArgs e)
    {
        _resultAutoHideTimer.Stop();
        _resultBannerHovered = false;
        _lastResult = null;
        RenderResultBanner();
    }
}

/// <summary>「写入成功」结果提示条的自动消失规则：只有成功结果且标题为「写入成功」时，10 秒无操作后自动关闭。</summary>
public static class ResultBannerAutoHide
{
    public const string Title = "写入成功";
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(10);

    public static bool Applies(bool isSuccess, string title) => isSuccess && title == Title;
}
