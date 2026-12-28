using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;
using KeyBinding = DuquxianToolbox.Plugin.MouseTsg809.Models.KeyBinding;

namespace DuquxianToolbox.Plugin.MouseTsg809.Views;

/// <summary>
/// 「按键映射」分区：左侧是鼠标俯视示意图（点击图上的按键即选中），右侧是选中按键的映射详情。
/// 详情面板只用一个下拉框：全部动作按 鼠标 / 键盘 / 多媒体 / 系统 / 宏 分组列出。
/// </summary>
public partial class Tsg809View
{
    /// <summary>物理按键名称，下标与 Binding.Index 一致（鼠标左键 / 鼠标右键 / 按压滚轮 / 左侧键 1 / 左侧键 2 / 滚轮后按键 / 滚轮向上 / 滚轮向下 / 滚轮后按键 2）。</summary>
    private static readonly string[] SlotTitles = TsgConstants.ButtonNames;

    /// <summary>详情标题下的一句出厂默认提示（纯关键词，避免长句）。</summary>
    private static readonly string[] SlotDefaultHints =
    [
        "已锁定，不可修改",
        "出厂默认：鼠标右键",
        "出厂默认：鼠标中键",
        "出厂默认：后退",
        "出厂默认：前进",
        "出厂默认：DPI 切换",
        "出厂默认：滚轮上",
        "出厂默认：滚轮下",
        "出厂默认：灯光切换",
    ];

    /// <summary>下拉框 Tag 的取值：与 XAML 模板中的 Trigger 对应（绿 = 与鼠标一致，橙 = 已修改未写入，红 = 宏已不存在）。</summary>
    private const string BindingTagSynced = "BindingSynced";
    private const string BindingTagPending = "BindingPending";
    private const string BindingTagError = "BindingError";

    /// <summary>按键映射的状态着色分类：详情下拉框与示意图叫出标签共用。</summary>
    private enum BindingVisualState
    {
        /// <summary>中性：鼠标左键（锁定）或找不到绑定，不上状态色。</summary>
        Neutral,

        /// <summary>与基线一致（绿）。</summary>
        Synced,

        /// <summary>已修改，尚未写入鼠标 / 尚未保存（橙）。</summary>
        Pending,

        /// <summary>绑定的宏已不存在（红边）。</summary>
        Error,
    }

    private int _selectedBindingIndex = 4;
    private ComboBox? _bindingCombo;

    /// <summary>
    /// 计算某个按键的状态着色分类（详情下拉框与示意图标签共用）：
    /// 绑定的宏已不存在（红）优先于已修改（橙），其余为与基线一致（绿）；
    /// 鼠标左键（锁定）或找不到绑定时保持中性。
    /// </summary>
    private BindingVisualState BindingVisualStateOf(KeyBinding? binding, CurrentLabelResult label)
    {
        if (binding is null || binding.Index == 0)
        {
            return BindingVisualState.Neutral;
        }

        if (label.MissingMacro)
        {
            return BindingVisualState.Error;
        }

        return IsBindingModified(binding) ? BindingVisualState.Pending : BindingVisualState.Synced;
    }

    private static string SlotTitle(int index)
        => TsgConstants.ButtonName(index);

    private static string SlotDefaultHint(int index)
        => index >= 0 && index < SlotDefaultHints.Length ? SlotDefaultHints[index] : "";

    private KeyBinding? FindBinding(int index) => Profile?.Bindings.FirstOrDefault(binding => binding.Index == index);

    /// <summary>把基线里的绑定按当前宏顺序重算宏顺序后的结果（不影响界面状态）。</summary>
    private KeyBinding? CanonicalBaselineBinding(int index)
    {
        var baseline = BaselineBinding(index);
        if (baseline is null || Profile is null)
        {
            return null;
        }

        var synced = TsgMacroUtils.SyncMacroBindingSlots([baseline.Clone()], Profile.Macros);
        return synced.Count > 0 ? synced[0] : baseline;
    }

    private bool CanResetBindingToBaseline(KeyBinding binding)
    {
        var canonical = CanonicalBaselineBinding(binding.Index);
        if (canonical is null || Profile is null)
        {
            return false;
        }

        if (TsgMacroUtils.CurrentLabel(canonical, Profile.Macros).MissingMacro)
        {
            return false;
        }

        return !SameBindingValues(canonical, binding);
    }

    // ------------------------------------------------------------------ 示意图

    private void RenderBindingSection()
    {
        if (Profile is null)
        {
            return;
        }

        RenderBindingDiagram();
        RenderBindingDetail();
    }

    private void SelectBinding(int index)
    {
        if (index < 0 || index >= SlotTitles.Length || _selectedBindingIndex == index)
        {
            return;
        }

        _selectedBindingIndex = index;
        RefreshDiagramVisuals();
        RenderBindingDetail();
    }

    // ------------------------------------------------------------------ 详情

    private void RenderBindingDetail()
    {
        // 重建前先关掉旧下拉框，避免弹出的浮层残留旧选项。
        if (_bindingCombo is not null)
        {
            _bindingCombo.IsDropDownOpen = false;
            _bindingCombo = null;
        }

        BindingDetailPanel.Children.Clear();
        var profile = Profile;
        if (profile is null)
        {
            return;
        }

        var binding = FindBinding(_selectedBindingIndex);
        if (binding is null)
        {
            BindingDetailPanel.Children.Add(TsgUi.Caption("未找到这个按键。"));
            return;
        }

        var title = SlotTitle(binding.Index);
        var locked = binding.Index == 0;
        var label = TsgMacroUtils.CurrentLabel(binding, profile.Macros);

        // ---- 标题行：物理按键名（与示意图一致） ----
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headText = new StackPanel();
        headText.Children.Add(TsgUi.Text(title, 15, "TextPrimaryBrush", FontWeights.SemiBold));
        var hintText = SlotDefaultHint(binding.Index);
        if (hintText.Length > 0)
        {
            var position = TsgUi.Caption(hintText);
            position.Margin = new Thickness(0, 3, 0, 0);
            headText.Children.Add(position);
        }

        Grid.SetColumn(headText, 0);
        head.Children.Add(headText);

        var tags = new WrapPanel { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right };
        if (IsBindingModified(binding))
        {
            var tag = TsgUi.Tag("已修改", "WarningTextBrush");
            tag.Margin = new Thickness(4, 2, 0, 0);
            tags.Children.Add(tag);
        }

        if (locked)
        {
            var tag = TsgUi.Tag("锁定", "TextTertiaryBrush");
            tag.Margin = new Thickness(4, 2, 0, 0);
            tags.Children.Add(tag);
        }

        Grid.SetColumn(tags, 1);
        head.Children.Add(tags);
        BindingDetailPanel.Children.Add(head);

        // ---- 锁定的鼠标左键 ----
        if (locked)
        {
            var note = TsgUi.Caption("此键固定为鼠标左键，不可修改。");
            note.Margin = new Thickness(0, 12, 0, 0);
            BindingDetailPanel.Children.Add(note);
            return;
        }

        // ---- 映射到：一个下拉框列出全部分组（鼠标 / 键盘 / 多媒体 / 系统 / 宏） ----
        var mapTitle = new TextBlock { Text = "映射到", FontSize = 12.5, Margin = new Thickness(0, 14, 0, 6) };
        mapTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        BindingDetailPanel.Children.Add(mapTitle);

        var items = TsgBindingChoices.Build(profile, binding);
        var combo = new ComboBox
        {
            ItemsSource = items,
            DisplayMemberPath = nameof(BindingChoice.Text),
            SelectedIndex = TsgBindingChoices.SelectedIndex(items, binding),
            IsEnabled = CanEdit,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        combo.ItemContainerStyle = BuildBindingComboItemStyle();

        // 按状态着色：由 Tag 触发 XAML 模板里的配色触发器（不在这里直接改 Background / BorderBrush）。
        var visualState = BindingVisualStateOf(binding, label);
        combo.Tag = visualState switch
        {
            BindingVisualState.Synced => BindingTagSynced,
            BindingVisualState.Pending => BindingTagPending,
            BindingVisualState.Error => BindingTagError,
            _ => null,
        };
        var hasDeviceBaseline = _deviceBaseline is not null;
        combo.ToolTip = visualState switch
        {
            BindingVisualState.Synced => hasDeviceBaseline ? "与鼠标当前配置一致" : "与本机保存的草稿一致",
            BindingVisualState.Pending => hasDeviceBaseline ? "已修改，尚未写入鼠标" : "已修改，尚未保存到本机",
            BindingVisualState.Error => "绑定的宏已不存在，请重新选择",
            _ => null,
        };
        ToolTipService.SetShowOnDisabled(combo, true);
        combo.Cursor = CanEdit ? Cursors.Hand : Cursors.Arrow;
        combo.SelectionChanged += (_, _) => OnBindingComboChanged(combo);
        _bindingCombo = combo;
        BindingDetailPanel.Children.Add(combo);

        // ---- 简短提示（一到两个关键词，不写长说明） ----
        if (label.IsMacro && !label.MissingMacro)
        {
            var note = TsgUi.Caption("删除该宏后，此键变为「禁用」。");
            note.Margin = new Thickness(0, 10, 0, 0);
            BindingDetailPanel.Children.Add(note);
        }

        if (binding.Index == 8)
        {
            var readbackNote = TsgUi.Caption("写入生效，不参与读回校验。");
            readbackNote.Margin = new Thickness(0, 10, 0, 0);
            readbackNote.ToolTip = "设备无法读回这个按键，界面显示的是上次写入（或出厂默认）的映射。";
            BindingDetailPanel.Children.Add(readbackNote);
        }

        // ---- 该按键相关的校验问题 ----
        foreach (var error in _errors)
        {
            if (!IsBindingError(error, binding.Index))
            {
                continue;
            }

            var line = TsgUi.Text($"• {error}", 12, "ErrorTextBrush", wrap: true);
            line.Margin = new Thickness(0, 8, 0, 0);
            BindingDetailPanel.Children.Add(line);
        }

        // ---- 恢复此键 ----
        var baseline = CanonicalBaselineBinding(binding.Index);
        string resetTip;
        if (baseline is null)
        {
            resetTip = "暂无可对照的基线";
        }
        else if (TsgMacroUtils.CurrentLabel(baseline, profile.Macros).MissingMacro)
        {
            resetTip = "基线里此键绑定的宏已被删除，无法恢复";
        }
        else
        {
            resetTip = _deviceBaseline is not null
                ? "恢复为设备基线中该按键的映射"
                : "恢复为上次保存的草稿中该按键的映射";
        }

        var resetButton = TsgUi.Button("恢复此键", "SecondaryButtonStyle", ResetBinding_Click, resetTip);
        resetButton.Padding = new Thickness(12, 5, 12, 5);
        resetButton.MinHeight = 30;
        resetButton.IsEnabled = CanEdit && CanResetBindingToBaseline(binding);
        resetButton.Margin = new Thickness(0, 14, 0, 0);
        resetButton.HorizontalAlignment = HorizontalAlignment.Left;
        ToolTipService.SetShowOnDisabled(resetButton, true);
        BindingDetailPanel.Children.Add(resetButton);
    }

    private static bool IsBindingError(string error, int bindingIndex)
    {
        var name = SlotTitle(bindingIndex);
        if (error.StartsWith(name + " ", StringComparison.Ordinal))
        {
            return true;
        }

        // “禁止修改鼠标左键绑定”只属于鼠标左键。
        return bindingIndex == 0 && error.Contains("鼠标左键", StringComparison.Ordinal);
    }

    private Style BuildBindingComboItemStyle()
    {
        var baseStyle = (Style)FindResource(typeof(ComboBoxItem));
        var style = new Style(typeof(ComboBoxItem), baseStyle);

        // 占位 / 提示项：不可选，禁用态样式（小号半粗三级文字）。
        var placeholder = new DataTrigger
        {
            Binding = new Binding(nameof(BindingChoice.IsPlaceholder)),
            Value = true,
        };
        placeholder.Setters.Add(new Setter(IsEnabledProperty, false));
        style.Triggers.Add(placeholder);

        // 分组标题：同样禁用（不可悬停、不可选中），再缩小字号并留出上间距与上一组区隔。
        var header = new DataTrigger
        {
            Binding = new Binding(nameof(BindingChoice.IsHeader)),
            Value = true,
        };
        header.Setters.Add(new Setter(IsEnabledProperty, false));
        header.Setters.Add(new Setter(Control.FontSizeProperty, 11.5));
        header.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 0)));
        style.Triggers.Add(header);
        return style;
    }

    // ------------------------------------------------------------------ 事件

    private void OnBindingComboChanged(ComboBox combo)
    {
        if (_suppress || !_loaded || Profile is null || !CanEdit)
        {
            return;
        }

        if (combo.SelectedItem is not BindingChoice choice || !choice.IsSelectable)
        {
            return;
        }

        var binding = FindBinding(_selectedBindingIndex);
        if (binding is null)
        {
            return;
        }

        // 已经是当前映射时忽略（例如控件重建后同步选中项）。
        if (TsgMacroUtils.SelectionLabel(binding) == choice.Id)
        {
            return;
        }

        ApplyBindingChoice(choice);
    }

    private void ApplyBindingChoice(BindingChoice choice)
    {
        var profile = Profile;
        if (profile is null || !CanEdit)
        {
            return;
        }

        if (TsgBindingChoices.Apply(profile, _selectedBindingIndex, choice) is null)
        {
            return;
        }

        AfterEdit(EditScope.Bindings);
    }

    private void ResetBinding_Click(object sender, RoutedEventArgs e)
    {
        var profile = Profile;
        if (profile is null || !CanEdit)
        {
            return;
        }

        var target = FindBinding(_selectedBindingIndex);
        var canonical = CanonicalBaselineBinding(_selectedBindingIndex);
        if (target is null || canonical is null)
        {
            return;
        }

        target.ActionId = canonical.ActionId;
        target.Type = canonical.Type;
        target.Code1 = canonical.Code1;
        target.Code2 = canonical.Code2;
        target.Code3 = canonical.Code3;
        target.Label = canonical.Label;
        target.MacroId = canonical.MacroId;

        profile.Bindings = TsgMacroUtils.SyncMacroBindingSlots(profile.Bindings, profile.Macros);
        AfterEdit(EditScope.Bindings);
    }
}
