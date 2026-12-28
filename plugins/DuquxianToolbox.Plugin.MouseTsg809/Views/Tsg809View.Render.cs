using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DuquxianToolbox.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Views;

/// <summary>界面渲染：设备卡（含操作行）、分区切换、校验汇总、概览与结果提示。</summary>
public partial class Tsg809View
{
    // ================================================================== 总入口

    private void RenderAll()
    {
        if (!_loaded)
        {
            return;
        }

        var ready = _state is not null && _loadError is null;
        LoadingCard.Visibility = !ready && _loadError is null ? Visibility.Visible : Visibility.Collapsed;
        LoadErrorCard.Visibility = _loadError is not null ? Visibility.Visible : Visibility.Collapsed;
        MainRoot.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        ScrollContentRoot.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (_loadError is not null)
        {
            LoadErrorText.Text = _loadError;
            RetryLoadButton.IsEnabled = _busy == Busy.None;
        }

        RenderResultBanner();
        if (!ready)
        {
            // 加载中 / 加载失败：MainRoot（含设备卡与操作行）隐藏，只显示加载或错误卡片。
            return;
        }

        RenderDeviceCard();
        RenderTabsVisibility();
        RenderValidationBanner();
        RenderOverview();
        if (_selectedTab == "config")
        {
            SyncConfigControls(preserveDpiFocus: false);
        }

        RenderBindingSection();
        RenderPresetBar();
        RenderMacroSection();
        RenderBottomBar();
    }

    /// <summary>某次编辑后的局部刷新：只更新当前可见区域，不重建获得焦点的编辑控件。</summary>
    private void AfterEdit(EditScope scope)
    {
        if (_state is null)
        {
            return;
        }

        Revalidate();
        ScheduleDraftSave();
        RenderValidationBanner();
        RenderBottomBar();
        if (_selectedTab == "overview")
        {
            RenderOverview();
        }
        else if (_selectedTab == "config")
        {
            SyncConfigControls(preserveDpiFocus: true);
        }

        if (_selectedTab == "bindings")
        {
            if (scope.HasFlag(EditScope.Bindings) || scope.HasFlag(EditScope.MacroList) || scope.HasFlag(EditScope.MacroTitle))
            {
                RenderBindingSection();
                RenderPresetBar();
            }
        }
        else if (_selectedTab == "macros")
        {
            if (scope.HasFlag(EditScope.MacroTitle))
            {
                RenderMacroList();
                RenderMacroUsage();
            }
            else if (scope.HasFlag(EditScope.MacroList) || scope.HasFlag(EditScope.MacroEditor))
            {
                RenderMacroSection();
            }
        }
    }

    private void RenderTabsVisibility()
    {
        OverviewTab.Visibility = _selectedTab == "overview" ? Visibility.Visible : Visibility.Collapsed;
        ConfigTab.Visibility = _selectedTab == "config" ? Visibility.Visible : Visibility.Collapsed;
        BindingsTab.Visibility = _selectedTab == "bindings" ? Visibility.Visible : Visibility.Collapsed;
        MacrosTab.Visibility = _selectedTab == "macros" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppress || !_loaded || _state is null)
        {
            return;
        }

        if (sender is not RadioButton { Tag: string tag } || tag == _selectedTab)
        {
            return;
        }

        if (_selectedTab == "macros")
        {
            _capturingKeys = false;
        }

        _selectedTab = tag;
        MainScroll.ScrollToTop();
        RenderTabsVisibility();
        switch (tag)
        {
            case "overview":
                RenderOverview();
                break;
            case "config":
                SyncConfigControls(preserveDpiFocus: false);
                break;
            case "bindings":
                RenderBindingSection();
                RenderPresetBar();
                break;
            case "macros":
                RenderMacroSection();
                break;
        }
    }

    // ================================================================== 设备状态卡

    /// <summary>设备卡上的紧凑状态芯片：灰字标签 + 半粗数值。</summary>
    private static Border MakeStatChip(string label, string value, string valueBrushKey)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(TsgUi.Text(label, 11.5, "TextTertiaryBrush"));
        var valueBlock = TsgUi.Text(value, 11.5, valueBrushKey, FontWeights.SemiBold);
        valueBlock.Margin = new Thickness(6, 0, 0, 0);
        row.Children.Add(valueBlock);
        var chip = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 2, 9, 3),
            Margin = new Thickness(0, 0, 6, 0),
            Child = row,
            VerticalAlignment = VerticalAlignment.Center,
        };
        chip.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
        return chip;
    }

    private void RenderDeviceCard()
    {
        var connected = Connected;
        var modelKnown = ModelKnown;

        DeviceNameText.Text = connected && !string.IsNullOrWhiteSpace(_device.Product) ? _device.Product : "TSG809";
        TsgUi.SetBrush(DeviceBadgeGlyph, connected ? "AccentTextBrush" : "TextTertiaryBrush");

        ConnectionBadgeText.Text = connected ? "已连接" : "未连接";
        TsgUi.SetBrush(ConnectionBadgeText, connected ? "SuccessTextBrush" : "TextTertiaryBrush");

        ReadOnlyBadge.Visibility = connected && !modelKnown ? Visibility.Visible : Visibility.Collapsed;

        if (connected)
        {
            DeviceSubtitleText.Visibility = Visibility.Collapsed;
        }
        else
        {
            DeviceSubtitleText.Visibility = Visibility.Visible;
            DeviceSubtitleText.Text = _deviceError is not null ? "读取设备状态失败" : "未连接 · 连接接收器或数据线";
        }

        // 状态区：电量圆环常显（未连接 / 读不到电量时显示灰色空环与 “--”）；
        // 固件与“充电中”提示仅连接后显示。
        DeviceStatsPanel.Visibility = Visibility.Visible;
        DeviceStatsPanel.Children.Clear();

        var ring = new BatteryRing { VerticalAlignment = VerticalAlignment.Center };
        ring.Update(connected ? _device.Battery : null, connected ? _device.Charging : null);

        var side = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var hasCharging = connected && _device.Charging == true;
        var hasFirmware = connected && !string.IsNullOrEmpty(_device.Firmware);
        if (hasCharging)
        {
            var chargingBlock = TsgUi.Text("充电中", 12, "SuccessTextBrush", FontWeights.SemiBold);
            if (hasFirmware)
            {
                chargingBlock.Margin = new Thickness(0, 0, 0, 4);
            }

            side.Children.Add(chargingBlock);
        }

        if (hasFirmware)
        {
            var firmwareChip = MakeStatChip("固件", _device.Firmware!, "TextPrimaryBrush");
            firmwareChip.HorizontalAlignment = HorizontalAlignment.Left;
            side.Children.Add(firmwareChip);
        }

        DeviceStatsPanel.Children.Add(ring);
        if (side.Children.Count > 0)
        {
            ring.Margin = new Thickness(0, 0, 12, 0);
            DeviceStatsPanel.Children.Add(side);
        }

        // 多设备选择
        var showPicker = _devices.Count > 1;
        DevicePickerSection.Visibility = showPicker ? Visibility.Visible : Visibility.Collapsed;
        if (showPicker)
        {
            _suppress = true;
            try
            {
                DevicePicker.ItemsSource = _devices.Select(device => device.DisplayName).ToList();
                DevicePicker.SelectedIndex = Math.Max(0, _devices.FindIndex(device => device.Id == _selectedDeviceId));
            }
            finally
            {
                _suppress = false;
            }
        }

        // 设备提示条：只在异常或未连接时出现，正常连接时不占空间
        string? glyph = null;
        string? text = null;
        var brushKey = "TextSecondaryBrush";
        if (_deviceError is not null)
        {
            glyph = "\uE783";
            text = $"刷新设备失败：{_deviceError}";
            brushKey = "ErrorTextBrush";
        }
        else if (!connected)
        {
            glyph = "\uE946";
            text = "未检测到鼠标 · 连接后点「刷新」";
            brushKey = "TextSecondaryBrush";
        }
        else if (!modelKnown)
        {
            glyph = "\uE7BA";
            text = "型号无法识别 · 已禁用读取与写入";
            brushKey = "WarningTextBrush";
        }

        if (text is null)
        {
            DeviceBannerRow.Visibility = Visibility.Collapsed;
        }
        else
        {
            DeviceBannerRow.Visibility = Visibility.Visible;
            DeviceBannerRow.BorderThickness = new Thickness(1);
            DeviceBannerRow.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
            DeviceBannerRow.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeBrush");
            DeviceBannerGlyph.Text = glyph;
            DeviceBannerGlyph.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            DeviceBannerText.Text = text;
            DeviceBannerText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        }

        // 操作区「刷新」按钮
        RefreshDevicesButton.IsEnabled = CanEdit;
        RefreshDevicesButton.Content = _busy == Busy.Refresh ? "刷新中…" : "刷新";
    }

    // ================================================================== 校验汇总 / 结果提示

    private void RenderValidationBanner()
    {
        if (_errors.Count == 0)
        {
            ValidationBanner.Visibility = Visibility.Collapsed;
            return;
        }

        ValidationBanner.Visibility = Visibility.Visible;
        ValidationBanner.SetResourceReference(Border.BorderBrushProperty, "ErrorTextBrush");
        ValidationBanner.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
        ValidationTitle.SetResourceReference(TextBlock.ForegroundProperty, "ErrorTextBrush");
        ValidationTitle.Text = $"还有 {_errors.Count} 项待修正";
        ValidationList.Children.Clear();
        foreach (var error in _errors.Take(MaxViolationLines))
        {
            var line = TsgUi.Text($"• {error}", 12, "TextSecondaryBrush", wrap: true);
            line.Margin = new Thickness(0, 2, 0, 0);
            ValidationList.Children.Add(line);
        }

        if (_errors.Count > MaxViolationLines)
        {
            var more = TsgUi.Text($"• 另有 {_errors.Count - MaxViolationLines} 项", 12, "TextTertiaryBrush", wrap: true);
            more.Margin = new Thickness(0, 2, 0, 0);
            ValidationList.Children.Add(more);
        }
    }

    private void RenderResultBanner()
    {
        var result = _lastResult;
        if (result is null
            || !Tsg809ResultBannerPolicy.ShouldShow(result.Kind == ResultKind.Error, result.Code))
        {
            ResultBanner.Visibility = Visibility.Collapsed;
            return;
        }

        ResultBanner.Visibility = Visibility.Visible;
        ResultTitle.Text = result.Title;
        ResultMessage.Text = result.Message;

        var brushKey = result.Kind switch
        {
            ResultKind.Success => "SuccessTextBrush",
            ResultKind.Error => "ErrorTextBrush",
            _ => "AccentTextBrush",
        };
        ResultStripe.SetResourceReference(Border.BackgroundProperty, brushKey);
        ResultTitle.SetResourceReference(TextBlock.ForegroundProperty, brushKey);

        var canRestore = result.Kind == ResultKind.Error
                         && result.Code == "apply-partial"
                         && _deviceBaseline is not null;
        ResultActionButton.Visibility = canRestore ? Visibility.Visible : Visibility.Collapsed;
        ResultActionButton.IsEnabled = CanEdit && CanWrite;
    }

    // ================================================================== 概览

    private static bool SameBindingValues(KeyBinding left, KeyBinding right)
        => left.Index == right.Index
           && left.ActionId == right.ActionId
           && left.Type == right.Type
           && left.Code1 == right.Code1
           && left.Code2 == right.Code2
           && left.Code3 == right.Code3
           && left.MacroId == right.MacroId;

    private KeyBinding? BaselineBinding(int index)
        => MarkerBaseline?.Bindings.FirstOrDefault(binding => binding.Index == index);

    private bool IsBindingModified(KeyBinding binding)
    {
        if (MarkerBaseline is null)
        {
            return false;
        }

        // 按当前宏顺序重算宏槽位后再比较，避免宏列表变动把未改动的宏映射误标为“已修改”。
        var original = CanonicalBaselineBinding(binding.Index);
        return original is null || !SameBindingValues(original, binding);
    }

    private int CountModifiedBindings(MouseProfile profile)
    {
        if (MarkerBaseline is null)
        {
            return 0;
        }

        var count = 0;
        foreach (var binding in profile.Bindings)
        {
            if (IsBindingModified(binding))
            {
                count += 1;
            }
        }

        return count;
    }

    private (int Bytes, string? Error) ComputeMacroUsage()
    {
        if (Profile is null)
        {
            return (0, null);
        }

        try
        {
            var storage = TsgProtocol.SerializeMacroStorage(Profile.Macros);
            return (storage.Length, null);
        }
        catch (Exception error)
        {
            return (-1, error.Message);
        }
    }

    private void RenderOverview()
    {
        var profile = Profile;
        if (profile is null)
        {
            return;
        }

        var config = profile.Config;
        var dpiNow = config.DpiIndex >= 0 && config.DpiIndex < config.DpiLevels.Count ? config.DpiLevels[config.DpiIndex] : 0;
        var modified = CountModifiedBindings(profile);
        var stepCount = profile.Macros.Sum(macro => macro.Steps.Count);
        var usage = ComputeMacroUsage();
        var rateLabel = config.ReportRateIndex >= 0 && config.ReportRateIndex < TsgConstants.ReportRateLabels.Length
            ? TsgConstants.ReportRateLabels[config.ReportRateIndex]
            : "--";
        var lightLabel = config.LightMode >= 0 && config.LightMode < TsgConstants.LightModeLabels.Length
            ? TsgConstants.LightModeLabels[config.LightMode]
            : "--";

        OverviewTilesPanel.Children.Clear();
        OverviewTilesPanel.Children.Add(TsgUi.StatTile($"{dpiNow} DPI", $"当前 DPI · 第 {config.DpiIndex + 1} 档"));
        OverviewTilesPanel.Children.Add(TsgUi.StatTile(rateLabel, "回报率"));
        OverviewTilesPanel.Children.Add(TsgUi.StatTile(lightLabel, "灯光"));
        OverviewTilesPanel.Children.Add(TsgUi.StatTile(
            modified == 0 ? "与基准一致" : $"已改 {modified} 项",
            "按键映射",
            modified == 0 ? null : "WarningTextBrush"));
        OverviewTilesPanel.Children.Add(TsgUi.StatTile(
            $"{profile.Macros.Count} 个宏",
            stepCount > 0 ? $"共 {stepCount} 步" : "无步骤",
            usage.Error is not null ? "ErrorTextBrush" : null));
        OverviewTilesPanel.Children.Add(TsgUi.StatTile(
            config.SleepMinutes == 255 ? "永不休眠" : $"{config.SleepMinutes} 分钟",
            "休眠"));

        // 状态：关键词式短标签
        var saveTag = _saveError is not null
            ? ("暂存失败", "ErrorTextBrush")
            : IsDirty ? ("待暂存", "WarningTextBrush") : ("已保存", "SuccessTextBrush");
        var syncTag = HasUnappliedChanges
            ? ("有未写入改动", "WarningTextBrush")
            : _deviceBaseline is not null ? ("与基线一致", "SuccessTextBrush") : ("无基线", "TextTertiaryBrush");

        WorkflowPanel.Children.Clear();
        var statusRow = new WrapPanel();
        statusRow.Children.Add(MakeStatusChip("草稿", saveTag.Item1, saveTag.Item2));
        statusRow.Children.Add(MakeStatusChip("设备", syncTag.Item1, syncTag.Item2));
        statusRow.Children.Add(MakeStatusChip("失败保护", "自动回滚", "AccentTextBrush"));
        WorkflowPanel.Children.Add(statusRow);
    }

    /// <summary>概览页的紧凑状态标签：灰字关键词 + 半粗状态词。</summary>
    private static Border MakeStatusChip(string label, string value, string valueBrushKey)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(TsgUi.Text(label, 12, "TextTertiaryBrush"));
        var valueBlock = TsgUi.Text(value, 12.5, valueBrushKey, FontWeights.SemiBold);
        valueBlock.Margin = new Thickness(7, 0, 0, 0);
        row.Children.Add(valueBlock);
        var chip = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(11, 6, 11, 6),
            Margin = new Thickness(0, 0, 8, 6),
            BorderThickness = new Thickness(1),
            Child = row,
        };
        chip.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
        chip.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeBrush");
        return chip;
    }

    // ================================================================== 设备卡内操作行（状态 + 读取/恢复/写入）

    private void RenderBottomBar()
    {
        var hasProfile = Profile is not null;
        string headline;
        string detail;
        if (_busy == Busy.Apply)
        {
            headline = "正在写入设备…";
            detail = "请勿断开鼠标";
        }
        else if (_busy == Busy.Read)
        {
            headline = "正在读取设备…";
            detail = "";
        }
        else if (_busy == Busy.Refresh)
        {
            headline = "正在刷新…";
            detail = "";
        }
        else if (_busy == Busy.Restore)
        {
            headline = "正在恢复基线…";
            detail = "";
        }
        else if (!hasProfile)
        {
            headline = "正在准备…";
            detail = "";
        }
        else if (_saveError is not null)
        {
            headline = "草稿暂存失败";
            detail = _saveError;
        }
        else if (!Connected)
        {
            headline = "未连接 · 仅编辑本地草稿";
            detail = "";
        }
        else if (!ModelKnown)
        {
            headline = "型号未识别 · 只读";
            detail = "";
        }
        else if (_errors.Count > 0)
        {
            headline = $"还有 {_errors.Count} 项待修正";
            detail = _errors[0];
        }
        else if (HasUnappliedChanges || IsDirty)
        {
            headline = "有改动未写入";
            detail = "";
        }
        else if (_deviceBaseline is not null)
        {
            headline = "与设备基线一致";
            detail = "";
        }
        else
        {
            headline = "草稿已保存";
            detail = "";
        }

        BarHeadline.Text = headline;
        BarDetail.Text = detail;
        BarDetail.ToolTip = detail.Length > 0 ? detail : null;
        BarDetail.Visibility = detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var emphasize = _busy == Busy.None && Connected && ModelKnown && _errors.Count == 0 && HasUnappliedChanges;
        BarHeadline.SetResourceReference(TextBlock.ForegroundProperty, emphasize ? "TextPrimaryBrush" : "TextSecondaryBrush");

        var connected = Connected;
        var modelKnown = ModelKnown;
        if (_busy == Busy.Read)
        {
            ReadBarButton.Content = "正在读取…";
            ReadBarButton.IsEnabled = false;
        }
        else if (_busy == Busy.Refresh)
        {
            ReadBarButton.Content = connected ? "从设备读取" : "正在连接…";
            ReadBarButton.IsEnabled = false;
        }
        else
        {
            ReadBarButton.Content = connected ? "从设备读取" : "连接 / 读取";
            ReadBarButton.IsEnabled = CanEdit && (!connected || modelKnown);
        }

        ReadBarButton.ToolTip = connected && !modelKnown
            ? "型号未识别，无法读取"
            : connected
                ? "读取 DPI、灯光与按键（宏保留本地内容）"
                : "连接鼠标并读取配置";
        ToolTipService.SetShowOnDisabled(ReadBarButton, true);
        ReadBarButton.SetResourceReference(FrameworkElement.StyleProperty, connected ? "SecondaryButtonStyle" : "PrimaryButtonStyle");

        RevertBaselineButton.IsEnabled = CanEdit && _deviceBaseline is not null && (HasUnappliedChanges || IsDirty);

        ApplyBarButton.IsEnabled = CanEdit && CanWrite && _errors.Count == 0;
        ApplyBarButton.Content = _busy == Busy.Apply ? "正在写入…" : "写入设备";
        ApplyBarButton.SetResourceReference(FrameworkElement.StyleProperty, HasUnappliedChanges ? "PrimaryButtonStyle" : "SecondaryButtonStyle");
        ApplyBarButton.ToolTip = !CanWrite
            ? "鼠标未连接或型号未识别"
            : _errors.Count > 0
                ? "请先修正配置问题"
                : HasUnappliedChanges
                    ? "写入鼠标并读回校验，失败自动回滚"
                    : "重新写入并覆盖设备";
        ToolTipService.SetShowOnDisabled(ApplyBarButton, true);
    }
}
