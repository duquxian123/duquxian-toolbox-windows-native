using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Views;

/// <summary>「配置」分区：DPI 档位（逐档即时校验）、灯光、回报与省电、游戏与传感器开关。</summary>
public partial class Tsg809View
{
    private bool _configBuilt;
    private bool _syncingConfig;
    private Border[] _dpiRows = [];
    private RadioButton[] _dpiRadios = [];
    private TextBox[] _dpiBoxes = [];
    private TextBlock[] _dpiHints = [];
    private TextBlock[] _dpiUnits = [];

    private CheckBox? _moveLightCheck;
    private CheckBox? _scrollReverseCheck;
    private CheckBox? _gameModeCheck;
    private CheckBox? _straightCheck;
    private CheckBox? _rippleCheck;
    private CheckBox? _motionSyncCheck;

    /// <summary>当前型号允许的 DPI 上限：3311 为 24000，其余（3395 或未知型号）为 26000。</summary>
    private int DpiUpperBound => ModelKnown ? MaxDpiLimit : TsgMacroUtils.DpiMax;

    // ------------------------------------------------------------------ 文本解析

    /// <summary>只接受纯数字文本（最多 6 位）；空串、负数、小数、空白以外的符号都视为无效草稿。</summary>
    private static bool TryParseDigits(string? text, out int value)
    {
        value = 0;
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0 || trimmed.Length > 6)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            if (ch < '0' || ch > '9')
            {
                return false;
            }
        }

        return int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private bool IsDpiDraftValid(string? text, out int value)
    {
        if (!TryParseDigits(text, out value))
        {
            return false;
        }

        return value >= TsgMacroUtils.DpiMin && value <= DpiUpperBound;
    }

    private string DescribeDpiDraftError(string? text)
    {
        var trimmed = (text ?? "").Trim();
        var bound = DpiUpperBound;
        if (trimmed.Length == 0)
        {
            return $"请输入 {TsgMacroUtils.DpiMin}–{bound}";
        }

        if (!TryParseDigits(trimmed, out var value))
        {
            return $"需为 {TsgMacroUtils.DpiMin}–{bound} 的整数";
        }

        if (value < TsgMacroUtils.DpiMin)
        {
            return $"不能低于 {TsgMacroUtils.DpiMin} DPI";
        }

        if (value > bound)
        {
            if (Model == Tsg809Model.M3311 && value <= TsgMacroUtils.DpiMax)
            {
                return $"上限为 {TsgMacroUtils.DpiMax3311} DPI";
            }

            return $"不能超过 {bound} DPI";
        }

        return "";
    }

    // ------------------------------------------------------------------ 构建

    private static CheckBox MakeSwitchCheck(string title) => new()
    {
        Content = title,
        FontWeight = FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center,
        MinWidth = 0,
    };

    private static Border MakeSwitchRow(string tooltip, CheckBox check, bool last)
    {
        check.ToolTip = tooltip;

        var row = new Border
        {
            Child = check,
            Padding = new Thickness(0, 8, 0, 8),
            BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1),
            Background = Brushes.Transparent,
            ToolTip = tooltip,
        };
        if (!last)
        {
            row.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        }

        return row;
    }

    private void BuildConfigControls()
    {
        if (_configBuilt)
        {
            return;
        }

        _configBuilt = true;

        // ---- DPI 档位 ----
        _dpiRows = new Border[TsgConstants.MaxDpiLevels];
        _dpiRadios = new RadioButton[TsgConstants.MaxDpiLevels];
        _dpiBoxes = new TextBox[TsgConstants.MaxDpiLevels];
        _dpiHints = new TextBlock[TsgConstants.MaxDpiLevels];
        _dpiUnits = new TextBlock[TsgConstants.MaxDpiLevels];
        DpiLevelsPanel.Children.Clear();

        var radioStyle = (Style)FindResource("DpiRadioStyle");
        for (var index = 0; index < TsgConstants.MaxDpiLevels; index++)
        {
            var rowIndex = index;
            var radio = new RadioButton
            {
                GroupName = "TsgDpi",
                Content = $"第 {index + 1} 档",
                Style = radioStyle,
                MinWidth = 88,
                VerticalAlignment = VerticalAlignment.Center,
            };
            radio.Checked += DpiRadio_Checked;

            var box = new TextBox
            {
                Width = 92,
                MaxLength = 6,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 4, 8, 4),
                MinHeight = 32,
            };
            box.SetResourceReference(Control.FontFamilyProperty, "MonoFontFamily");
            box.TextChanged += DpiBox_TextChanged;
            box.LostFocus += DpiBox_LostFocus;
            box.PreviewKeyDown += DpiBox_KeyDown;

            var unit = TsgUi.Text("DPI", 12.5, "TextSecondaryBrush");
            unit.VerticalAlignment = VerticalAlignment.Center;
            unit.Margin = new Thickness(8, 0, 0, 0);

            // 两列三行排布，单元格较窄：提示允许在剩余宽度内换行，不裁掉文字。
            var hint = TsgUi.Text("", 11.5, "ErrorTextBrush", wrap: true);
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.Margin = new Thickness(12, 0, 0, 0);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(radio, 0);
            Grid.SetColumn(box, 1);
            Grid.SetColumn(unit, 2);
            Grid.SetColumn(hint, 3);
            grid.Children.Add(radio);
            grid.Children.Add(box);
            grid.Children.Add(unit);
            grid.Children.Add(hint);

            // 列间留 12px 空隙（左列右边距 6 + 右列左边距 6），行间保持 6px。
            var leftColumn = index % 2 == 0;
            var row = new Border
            {
                Child = grid,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(leftColumn ? 0 : 6, 0, leftColumn ? 6 : 0, 6),
                BorderThickness = new Thickness(1),
            };

            _dpiRows[rowIndex] = row;
            _dpiRadios[rowIndex] = radio;
            _dpiBoxes[rowIndex] = box;
            _dpiHints[rowIndex] = hint;
            _dpiUnits[rowIndex] = unit;
            DpiLevelsPanel.Children.Add(row);
        }

        // ---- 静态下拉框：只设置一次选项，之后通过 SelectedIndex 同步 ----
        LightModeCombo.ItemsSource = TsgConstants.LightModeLabels;
        ReportRateCombo.ItemsSource = TsgConstants.ReportRateLabels;
        WakeupCombo.ItemsSource = new[] { "点击唤醒", "移动唤醒" };

        // ---- 开关 ----
        _moveLightCheck = MakeSwitchCheck("移动灯光");
        _moveLightCheck.Checked += MoveLight_Changed;
        _moveLightCheck.Unchecked += MoveLight_Changed;

        _scrollReverseCheck = MakeSwitchCheck("滚轮反向");
        _scrollReverseCheck.Checked += ScrollReverse_Changed;
        _scrollReverseCheck.Unchecked += ScrollReverse_Changed;

        LightSwitchesPanel.Children.Clear();
        LightSwitchesPanel.Children.Add(MakeSwitchRow("移动鼠标时点亮灯光", _moveLightCheck, last: false));
        LightSwitchesPanel.Children.Add(MakeSwitchRow("反向滚动", _scrollReverseCheck, last: true));

        _gameModeCheck = MakeSwitchCheck("电竞模式");
        _gameModeCheck.Checked += GameMode_Changed;
        _gameModeCheck.Unchecked += GameMode_Changed;

        _straightCheck = MakeSwitchCheck("直线修正");
        _straightCheck.Checked += Straight_Changed;
        _straightCheck.Unchecked += Straight_Changed;

        _rippleCheck = MakeSwitchCheck("波纹控制");
        _rippleCheck.Checked += Ripple_Changed;
        _rippleCheck.Unchecked += Ripple_Changed;

        _motionSyncCheck = MakeSwitchCheck("Motion Sync");
        _motionSyncCheck.Checked += MotionSync_Changed;
        _motionSyncCheck.Unchecked += MotionSync_Changed;

        SensorSwitchesPanel.Children.Clear();
        SensorSwitchesPanel.Children.Add(MakeSwitchRow("降低延迟", _gameModeCheck, last: false));
        SensorSwitchesPanel.Children.Add(MakeSwitchRow("轨迹更直", _straightCheck, last: false));
        SensorSwitchesPanel.Children.Add(MakeSwitchRow("减少高 DPI 抖动", _rippleCheck, last: false));
        SensorSwitchesPanel.Children.Add(MakeSwitchRow("回报节奏更均匀", _motionSyncCheck, last: true));
    }

    // ------------------------------------------------------------------ 从模型同步到控件

    /// <summary>
    /// 把配置从模型同步到控件（不触发事件）。
    /// preserveFocus 为 true 时，正在输入的 DPI / 休眠文本框保留用户草稿，只重新判定红框与提示。
    /// </summary>
    private void SyncConfigControls(bool preserveDpiFocus)
    {
        if (Profile is null)
        {
            return;
        }

        if (!_configBuilt)
        {
            BuildConfigControls();
        }

        var config = Profile.Config;
        var bound = DpiUpperBound;
        _syncingConfig = true;
        _suppress = true;
        try
        {
            ConfigTab.IsEnabled = CanEdit;

            DpiCaptionText.Text = $"{TsgMacroUtils.DpiMin}–{bound} DPI";

            var dpiNow = config.DpiIndex >= 0 && config.DpiIndex < config.DpiLevels.Count ? config.DpiLevels[config.DpiIndex] : 0;
            DpiCurrentBadgeText.Text = config.DpiIndex >= 0 && config.DpiIndex < TsgConstants.MaxDpiLevels
                ? $"当前：第 {config.DpiIndex + 1} 档 · {dpiNow} DPI"
                : "当前档位无效";

            for (var index = 0; index < TsgConstants.MaxDpiLevels; index++)
            {
                var value = index < config.DpiLevels.Count ? config.DpiLevels[index] : 0;
                _dpiRadios[index].IsChecked = config.DpiIndex == index;
                var focused = preserveDpiFocus && _dpiBoxes[index].IsKeyboardFocusWithin;
                if (!focused)
                {
                    var text = value.ToString(CultureInfo.InvariantCulture);
                    if (_dpiBoxes[index].Text != text)
                    {
                        _dpiBoxes[index].Text = text;
                    }
                }

                // 无论是否保留草稿，都按当前文本重新判定红框与提示。
                RefreshDpiRowVisual(index);
            }

            LightModeCombo.SelectedIndex = config.LightMode >= 0 && config.LightMode < TsgConstants.LightModeLabels.Length
                ? config.LightMode
                : -1;
            ReportRateCombo.SelectedIndex = config.ReportRateIndex >= 0 && config.ReportRateIndex < TsgConstants.ReportRateLabels.Length
                ? config.ReportRateIndex
                : -1;
            WakeupCombo.SelectedIndex = config.WakeupMode is 0 or 1 ? config.WakeupMode : -1;

            _moveLightCheck!.IsChecked = config.MoveLight;
            _scrollReverseCheck!.IsChecked = config.ScrollReverse;

            _gameModeCheck!.IsChecked = config.GameMode;
            _straightCheck!.IsChecked = (config.SensorFlags & TsgMacroUtils.SensorFlagStraight) != 0;
            _rippleCheck!.IsChecked = (config.SensorFlags & TsgMacroUtils.SensorFlagRipple) != 0;
            _motionSyncCheck!.IsChecked = (config.SensorFlags & TsgMacroUtils.SensorFlagMotionSync) != 0;

            var sleep = config.SleepMinutes;
            var sliderValue = Math.Clamp(sleep, 0, 100);
            if (Math.Abs(SleepSlider.Value - sliderValue) > 0.0001)
            {
                SleepSlider.Value = sliderValue;
            }

            if (!(preserveDpiFocus && SleepBox.IsKeyboardFocusWithin))
            {
                var text = sleep.ToString(CultureInfo.InvariantCulture);
                if (SleepBox.Text != text)
                {
                    SleepBox.Text = text;
                }
            }

            RefreshSleepVisual();
        }
        finally
        {
            _suppress = false;
            _syncingConfig = false;
        }
    }

    // ------------------------------------------------------------------ DPI 档位事件

    private void DpiRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppress || _syncingConfig || Profile is null)
        {
            return;
        }

        var index = Array.IndexOf(_dpiRadios, sender);
        if (index < 0 || index == Profile.Config.DpiIndex)
        {
            return;
        }

        Profile.Config.DpiIndex = index;
        AfterEdit(EditScope.Config);
    }

    private void DpiBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppress || _syncingConfig || Profile is null)
        {
            return;
        }

        var index = Array.IndexOf(_dpiBoxes, sender);
        if (index < 0)
        {
            return;
        }

        // 只要文本落在允许范围内就即时提交；越限/非法草稿只标红，不改模型。
        if (!IsDpiDraftValid(_dpiBoxes[index].Text, out var value))
        {
            RefreshDpiRowVisual(index);
            return;
        }

        if (index >= Profile.Config.DpiLevels.Count)
        {
            return;
        }

        if (Profile.Config.DpiLevels[index] == value)
        {
            RefreshDpiRowVisual(index);
            return;
        }

        Profile.Config.DpiLevels[index] = value;
        AfterEdit(EditScope.Config);
    }

    private void DpiBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppress || _syncingConfig || Profile is null)
        {
            return;
        }

        var index = Array.IndexOf(_dpiBoxes, sender);
        if (index >= 0)
        {
            CommitDpiFromBox(index);
        }
    }

    private void DpiBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        var index = Array.IndexOf(_dpiBoxes, sender);
        if (index >= 0 && Profile is not null)
        {
            CommitDpiFromBox(index);
        }
    }

    /// <summary>失焦或回车：把草稿钳到 [200, 上限]（空/非数字则还原为模型值），再刷新红框。</summary>
    private void CommitDpiFromBox(int index)
    {
        if (Profile is null || index < 0 || index >= _dpiBoxes.Length)
        {
            return;
        }

        var config = Profile.Config;
        while (config.DpiLevels.Count < TsgConstants.MaxDpiLevels)
        {
            config.DpiLevels.Add(TsgMacroUtils.DpiMin);
        }

        var box = _dpiBoxes[index];
        var current = config.DpiLevels[index];
        int target;
        if (TryParseDigits(box.Text, out var parsed))
        {
            target = TsgMacroUtils.ClampDpi(parsed, DpiUpperBound);
        }
        else
        {
            target = current < TsgMacroUtils.DpiMin || current > DpiUpperBound
                ? TsgMacroUtils.ClampDpi(current, DpiUpperBound)
                : current;
        }

        var text = target.ToString(CultureInfo.InvariantCulture);
        _suppress = true;
        try
        {
            if (box.Text != text)
            {
                box.Text = text;
            }
        }
        finally
        {
            _suppress = false;
        }

        if (target != current)
        {
            config.DpiLevels[index] = target;
            AfterEdit(EditScope.Config);
        }
        else
        {
            RefreshDpiRowVisual(index);
        }
    }

    private void RefreshDpiRowVisual(int index)
    {
        var valid = IsDpiDraftValid(_dpiBoxes[index].Text, out _);
        _dpiHints[index].Text = valid ? "" : DescribeDpiDraftError(_dpiBoxes[index].Text);

        var selected = Profile is not null && Profile.Config.DpiIndex == index;
        var row = _dpiRows[index];
        row.BorderThickness = new Thickness(1);
        row.SetResourceReference(
            Border.BorderBrushProperty,
            !valid ? "ErrorTextBrush" : selected ? "AccentBrush" : "ControlStrokeBrush");
        row.SetResourceReference(
            Border.BackgroundProperty,
            selected ? "AccentSubtleBrush" : "ControlBackgroundBrush");
        var hintColor = valid ? "TextTertiaryBrush" : "ErrorTextBrush";
        _dpiHints[index].SetResourceReference(TextBlock.ForegroundProperty, hintColor);
    }

    // ------------------------------------------------------------------ 灯光 / 回报率 / 唤醒

    private void CommitConfigEdit(Action<Tsg809Config> mutate)
    {
        if (!CanEdit || Profile is null)
        {
            return;
        }

        mutate(Profile.Config);
        AfterEdit(EditScope.Config);
    }

    private void LightMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || _syncingConfig || !_loaded || Profile is null)
        {
            return;
        }

        var index = LightModeCombo.SelectedIndex;
        if (index < 0 || index == Profile.Config.LightMode)
        {
            return;
        }

        CommitConfigEdit(config => config.LightMode = index);
    }

    private void ReportRate_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || _syncingConfig || !_loaded || Profile is null)
        {
            return;
        }

        var index = ReportRateCombo.SelectedIndex;
        if (index < 0 || index == Profile.Config.ReportRateIndex)
        {
            return;
        }

        CommitConfigEdit(config => config.ReportRateIndex = index);
    }

    private void Wakeup_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || _syncingConfig || !_loaded || Profile is null)
        {
            return;
        }

        var index = WakeupCombo.SelectedIndex;
        if (index is not (0 or 1) || index == Profile.Config.WakeupMode)
        {
            return;
        }

        CommitConfigEdit(config => config.WakeupMode = index);
    }

    // ------------------------------------------------------------------ 休眠时间

    private const string SleepHintNormal = "0–100 分钟 · 255 为永不休眠";
    private const string SleepHintError = "需为 0–255 的整数";

    private void RefreshSleepVisual()
    {
        var valid = TryParseDigits(SleepBox.Text, out var value) && value <= 255;
        SleepBox.SetResourceReference(Control.BorderBrushProperty, valid ? "ControlStrokeBrush" : "ErrorTextBrush");
        if (valid)
        {
            SleepHint.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
            SleepHint.Text = SleepHintNormal;
        }
        else
        {
            SleepHint.SetResourceReference(TextBlock.ForegroundProperty, "ErrorTextBrush");
            SleepHint.Text = SleepHintError;
        }
    }

    private void SleepSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppress || _syncingConfig || !_loaded || Profile is null)
        {
            return;
        }

        var value = (int)Math.Round(SleepSlider.Value, MidpointRounding.AwayFromZero);
        if (value < 0 || value > 255 || value == Profile.Config.SleepMinutes)
        {
            return;
        }

        CommitConfigEdit(config => config.SleepMinutes = value);
    }

    private void SleepBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppress || _syncingConfig || !_loaded || Profile is null)
        {
            return;
        }

        RefreshSleepVisual();
        if (!TryParseDigits(SleepBox.Text, out var value) || value > 255)
        {
            return;
        }

        if (value == Profile.Config.SleepMinutes)
        {
            return;
        }

        CommitConfigEdit(config => config.SleepMinutes = value);
    }

    private void SleepBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppress || _syncingConfig || Profile is null)
        {
            return;
        }

        CommitSleepFromBox();
    }

    private void SleepBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        if (Profile is not null)
        {
            CommitSleepFromBox();
            SleepBox.SelectAll();
        }
    }

    /// <summary>失焦或回车：空/非数字还原为模型值，其余钳到 0–255。</summary>
    private void CommitSleepFromBox()
    {
        if (Profile is null)
        {
            return;
        }

        var config = Profile.Config;
        int target;
        if (TryParseDigits(SleepBox.Text, out var parsed))
        {
            target = Math.Clamp(parsed, 0, 255);
        }
        else
        {
            target = Math.Clamp(config.SleepMinutes, 0, 255);
        }

        var text = target.ToString(CultureInfo.InvariantCulture);
        _suppress = true;
        try
        {
            if (SleepBox.Text != text)
            {
                SleepBox.Text = text;
            }
        }
        finally
        {
            _suppress = false;
        }

        if (target != config.SleepMinutes)
        {
            CommitConfigEdit(current => current.SleepMinutes = target);
        }
        else
        {
            RefreshSleepVisual();
        }
    }

    // ------------------------------------------------------------------ 开关

    private void MoveLight_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || _syncingConfig || !_loaded || Profile is null)
        {
            return;
        }

        var on = _moveLightCheck?.IsChecked == true;
        if (on == Profile.Config.MoveLight)
        {
            return;
        }

        CommitConfigEdit(config => config.MoveLight = on);
    }

    private void ScrollReverse_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || _syncingConfig || !_loaded || Profile is null)
        {
            return;
        }

        var on = _scrollReverseCheck?.IsChecked == true;
        if (on == Profile.Config.ScrollReverse)
        {
            return;
        }

        CommitConfigEdit(config => config.ScrollReverse = on);
    }

    private void GameMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || _syncingConfig || !_loaded || Profile is null)
        {
            return;
        }

        var on = _gameModeCheck?.IsChecked == true;
        if (on == Profile.Config.GameMode)
        {
            return;
        }

        CommitConfigEdit(config => config.GameMode = on);
    }

    private void ToggleSensorFlag(CheckBox? box, int flag)
    {
        if (_suppress || _syncingConfig || !_loaded || Profile is null || box is null)
        {
            return;
        }

        var on = box.IsChecked == true;
        var wasOn = (Profile.Config.SensorFlags & flag) != 0;
        if (on == wasOn)
        {
            return;
        }

        // 只改动这一位，其余传感器位保持原样。
        CommitConfigEdit(config => config.SensorFlags = on ? (config.SensorFlags | flag) : (config.SensorFlags & ~flag));
    }

    private void Straight_Changed(object sender, RoutedEventArgs e) => ToggleSensorFlag(_straightCheck, TsgMacroUtils.SensorFlagStraight);

    private void Ripple_Changed(object sender, RoutedEventArgs e) => ToggleSensorFlag(_rippleCheck, TsgMacroUtils.SensorFlagRipple);

    private void MotionSync_Changed(object sender, RoutedEventArgs e) => ToggleSensorFlag(_motionSyncCheck, TsgMacroUtils.SensorFlagMotionSync);
}
