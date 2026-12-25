using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using DuquxianToolbox.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;
using KeyBinding = DuquxianToolbox.Plugin.MouseTsg809.Models.KeyBinding;

namespace DuquxianToolbox.Plugin.MouseTsg809.Views;

/// <summary>
/// 「宏」分区：左侧宏列表，右侧步骤编辑器（重命名 / 清空 / 删除 / 键盘、鼠标、延时步骤构建 / 步骤上移下移删除）。
/// 编辑时实时展示 4096 字节存储占用与 100 步上限。
/// </summary>
public partial class Tsg809View
{
    private sealed record KeyboardComboItem(string Text, int Usage, bool IsHeader)
    {
        public override string ToString() => Text;
    }

    private const int MacroUsageWarningBytes = 3686;

    private static readonly IReadOnlyList<KeyboardComboItem> KeyboardComboItems = BuildKeyboardComboItems();

    private string? _selectedMacroId;
    private bool _capturingKeys;
    private string _captureHint = "";
    private int _selectedKbUsage = 0x04;
    private int _selectedMouseCode = 1;
    private string _delayDraft = "50";
    private string _delayHint = "";

    // 仅用于在“不重建编辑器”的情况下就近刷新提示文字与占用条
    private TextBlock? _kbHintBlock;
    private TextBlock? _mouseHintBlock;
    private TextBlock? _delayHintBlock;
    private ProgressBar? _macroUsageBar;
    private TextBlock? _macroUsageText;

    private static List<KeyboardComboItem> BuildKeyboardComboItems()
    {
        var list = new List<KeyboardComboItem>();
        string? group = null;
        foreach (var choice in TsgKeycodes.KeyboardKeyChoices)
        {
            if (choice.Group != group)
            {
                group = choice.Group;
                list.Add(new KeyboardComboItem($"— {group} —", 0, true));
            }

            list.Add(new KeyboardComboItem(choice.Label, choice.Usage, false));
        }

        return list;
    }

    private MouseMacro? SelectedMacro => _selectedMacroId is null
        ? null
        : Profile?.Macros.FirstOrDefault(macro => macro.Id == _selectedMacroId);

    private void EnsureSelectedMacro()
    {
        var macros = Profile?.Macros;
        if (macros is null || macros.Count == 0)
        {
            _selectedMacroId = null;
            return;
        }

        if (_selectedMacroId is not null && macros.Any(macro => macro.Id == _selectedMacroId))
        {
            return;
        }

        _selectedMacroId = macros[0].Id;
    }

    private void RenderMacroSection()
    {
        EnsureSelectedMacro();
        RenderMacroList();
        RenderMacroEditor();
    }

    // ------------------------------------------------------------------ 宏列表

    private bool IsMacroModified(MouseMacro macro)
    {
        var baseline = MarkerBaseline;
        if (baseline is null)
        {
            return false;
        }

        var original = baseline.Macros.FirstOrDefault(item => item.Id == macro.Id);
        return original is null || !TsgMacroUtils.MacrosSemanticallyEqual([macro], [original]);
    }

    private void RenderMacroList()
    {
        var profile = Profile;
        if (profile is null)
        {
            return;
        }

        var macros = profile.Macros;
        MacroListCaption.Text = $"{macros.Count} / {TsgMacroUtils.MaxMacros}";
        MacroLimitHint.Visibility = macros.Count >= TsgMacroUtils.MaxMacros ? Visibility.Visible : Visibility.Collapsed;
        AddMacroButton.IsEnabled = CanEdit && macros.Count < TsgMacroUtils.MaxMacros;

        MacroListPanel.Children.Clear();
        if (macros.Count == 0)
        {
            var empty = TsgUi.Caption("还没有宏，点「新建」创建。");
            empty.Margin = new Thickness(2, 6, 0, 0);
            MacroListPanel.Children.Add(empty);
            return;
        }

        var rowStyle = (Style)FindResource("SelectCardRadioStyle");
        foreach (var macro in macros)
        {
            var macroId = macro.Id;
            var isSelected = macroId == _selectedMacroId;
            var radio = new RadioButton
            {
                GroupName = "TsgMacro",
                Style = rowStyle,
                IsChecked = isSelected,
                IsEnabled = CanEdit,
                Content = BuildMacroRowContent(macro, profile),
            };
            radio.Checked += (_, _) =>
            {
                if (_suppress || !_loaded || _selectedMacroId == macroId)
                {
                    return;
                }

                _selectedMacroId = macroId;
                _capturingKeys = false;
                _captureHint = "";
                RenderMacroList();
                RenderMacroEditor();
            };
            MacroListPanel.Children.Add(radio);
        }
    }

    private FrameworkElement BuildMacroRowContent(MouseMacro macro, MouseProfile profile)
    {
        var titles = string.IsNullOrWhiteSpace(macro.Title) ? "未命名宏" : macro.Title.Trim();
        var boundNames = profile.Bindings
            .Where(binding => binding.MacroId == macro.Id || binding.ActionId == $"macro:{macro.Id}")
            .OrderBy(binding => binding.Index)
            .Select(binding => TsgConstants.ButtonName(binding.Index))
            .ToList();
        var bound = boundNames.Count > 0 ? $"已绑定：{string.Join("、", boundNames)}" : "未绑定按键";

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel();
        text.Children.Add(TsgUi.Text(titles, 13, "TextPrimaryBrush", FontWeights.SemiBold, trim: true));
        var caption = TsgUi.Caption($"{macro.Steps.Count} 步 · {bound}");
        caption.Margin = new Thickness(0, 2, 0, 0);
        text.Children.Add(caption);
        Grid.SetColumn(text, 0);
        grid.Children.Add(text);

        if (IsMacroModified(macro))
        {
            var tag = TsgUi.Tag("已修改", "WarningTextBrush");
            tag.VerticalAlignment = VerticalAlignment.Top;
            tag.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(tag, 1);
            grid.Children.Add(tag);
        }

        return grid;
    }

    // ------------------------------------------------------------------ 编辑器：空状态 / 主体

    private void RenderMacroEditor()
    {
        MacroEditorPanel.Children.Clear();
        _kbHintBlock = null;
        _mouseHintBlock = null;
        _delayHintBlock = null;
        _macroUsageBar = null;
        _macroUsageText = null;

        var profile = Profile;
        var macro = SelectedMacro;
        if (profile is null || macro is null)
        {
            _capturingKeys = false;
            RenderMacroEmptyState();
            return;
        }

        var canEdit = CanEdit;
        var stepCount = macro.Steps.Count;
        var stepLimitReached = stepCount >= TsgMacroUtils.MaxMacroSteps;
        var macroId = macro.Id;

        MacroEditorPanel.Children.Add(BuildMacroEditorHeader(macro, canEdit));

        MacroEditorPanel.Children.Add(BuildMacroUsageBlock(macro));

        MacroEditorPanel.Children.Add(BuildStepBuilder(macro, canEdit, stepLimitReached));

        // ---- 步骤列表表头 ----
        var headRow = new DockPanel { Margin = new Thickness(0, 14, 0, 6), LastChildFill = true };
        var countText = TsgUi.Text(
            $"{stepCount} / {TsgMacroUtils.MaxMacroSteps} 步",
            12.5,
            stepLimitReached ? "WarningTextBrush" : "TextTertiaryBrush",
            FontWeights.SemiBold);
        DockPanel.SetDock(countText, Dock.Right);
        headRow.Children.Add(countText);
        headRow.Children.Add(TsgUi.Text("步骤列表", 13, "TextPrimaryBrush", FontWeights.SemiBold));
        MacroEditorPanel.Children.Add(headRow);

        if (stepLimitReached)
        {
            var limitNote = TsgUi.Caption($"已达 {TsgMacroUtils.MaxMacroSteps} 步上限", brushKey: "WarningTextBrush");
            limitNote.Margin = new Thickness(0, 0, 0, 6);
            MacroEditorPanel.Children.Add(limitNote);
        }

        if (stepCount == 0)
        {
            var empty = TsgUi.Caption("还没有步骤，在上方添加。");
            empty.Margin = new Thickness(0, 6, 0, 6);
            MacroEditorPanel.Children.Add(empty);
        }
        else
        {
            for (var index = 0; index < stepCount; index++)
            {
                MacroEditorPanel.Children.Add(BuildStepRow(macroId, index, stepCount, macro.Steps[index]));
            }
        }
    }

    private void RenderMacroEmptyState()
    {
        var stack = new StackPanel
        {
            Margin = new Thickness(0, 24, 0, 24),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        stack.Children.Add(TsgUi.Icon("\uE7C3", 22, "TextTertiaryBrush"));
        var title = TsgUi.Text("先创建或选择一个宏", 14, "TextPrimaryBrush", FontWeights.SemiBold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.Margin = new Thickness(0, 10, 0, 0);
        stack.Children.Add(title);
        var caption = TsgUi.Caption("点左侧「新建」添加宏");
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        caption.TextAlignment = TextAlignment.Center;
        caption.Margin = new Thickness(0, 4, 0, 0);
        stack.Children.Add(caption);
        MacroEditorPanel.Children.Add(stack);
    }

    private FrameworkElement BuildMacroEditorHeader(MouseMacro macro, bool canEdit)
    {
        var macroId = macro.Id;
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameStack = new StackPanel();
        var titleBox = new TextBox
        {
            Text = macro.Title,
            MaxLength = 40,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Padding = new Thickness(9, 5, 9, 5),
            MinHeight = 34,
            IsEnabled = canEdit,
            ToolTip = "给宏起个好记的名字（最多 40 个字符）",
        };
        titleBox.TextChanged += (_, _) => OnMacroTitleChanged(macroId, titleBox);
        nameStack.Children.Add(titleBox);
        Grid.SetColumn(nameStack, 0);
        head.Children.Add(nameStack);

        var actions = new WrapPanel
        {
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(8, 0, 0, 0),
        };

        var clearButton = SmallButton("清空步骤", "SecondaryButtonStyle", (_, _) => ClearMacroSteps(macroId), "清空这个宏里的全部步骤");
        clearButton.IsEnabled = canEdit && macro.Steps.Count > 0;
        actions.Children.Add(clearButton);

        var deleteButton = SmallButton("删除宏", "DangerButtonStyle", (_, _) => DeleteMacro(macroId), "删除这个宏；正在使用它的按键会恢复为「禁用」");
        deleteButton.IsEnabled = canEdit;
        actions.Children.Add(deleteButton);

        Grid.SetColumn(actions, 1);
        head.Children.Add(actions);
        return head;
    }

    private FrameworkElement BuildMacroUsageBlock(MouseMacro macro)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };

        var usageRow = new Grid();
        usageRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        usageRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var usageText = TsgUi.Text("", 12, "TextSecondaryBrush");
        usageText.ToolTip = "全部宏合计容量上限；超出后无法写入";
        Grid.SetColumn(usageText, 0);
        usageRow.Children.Add(usageText);

        var stepLimitReached = macro.Steps.Count >= TsgMacroUtils.MaxMacroSteps;
        var stepCountText = TsgUi.Text(
            $"{macro.Steps.Count} / {TsgMacroUtils.MaxMacroSteps} 步",
            12,
            stepLimitReached ? "WarningTextBrush" : "TextTertiaryBrush",
            FontWeights.SemiBold);
        stepCountText.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(stepCountText, 1);
        usageRow.Children.Add(stepCountText);
        stack.Children.Add(usageRow);

        var bar = new ProgressBar
        {
            Style = (Style)FindResource("UsageBarStyle"),
            Margin = new Thickness(0, 6, 0, 0),
            IsTabStop = false,
            ToolTip = "全部宏合计容量上限；超出后无法写入",
        };
        stack.Children.Add(bar);

        _macroUsageBar = bar;
        _macroUsageText = usageText;
        RenderMacroUsage();
        return stack;
    }

    /// <summary>刷新存储占用条与占用文字（在编辑器已构建时调用）。</summary>
    private void RenderMacroUsage()
    {
        if (_macroUsageBar is null || _macroUsageText is null || Profile is null)
        {
            return;
        }

        var usage = ComputeMacroUsage();
        if (usage.Error is not null)
        {
            _macroUsageBar.Value = _macroUsageBar.Maximum;
            _macroUsageBar.SetResourceReference(ProgressBar.ForegroundProperty, "ErrorTextBrush");
            _macroUsageText.Text = usage.Error;
            _macroUsageText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorTextBrush");
            return;
        }

        var total = Math.Clamp(usage.Bytes, 0, TsgProtocol.MacroStorageSize);
        _macroUsageBar.Value = total;
        var brushKey = usage.Bytes >= MacroUsageWarningBytes ? "WarningTextBrush" : "AccentBrush";
        _macroUsageBar.SetResourceReference(ProgressBar.ForegroundProperty, brushKey);
        var percent = (int)Math.Round(total * 100.0 / TsgProtocol.MacroStorageSize, MidpointRounding.AwayFromZero);
        _macroUsageText.Text = $"容量 {percent}%";
        _macroUsageText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
    }

    // ------------------------------------------------------------------ 步骤构建器

    private static Button SmallButton(string content, string styleKey, RoutedEventHandler click, string? toolTip = null)
    {
        var button = TsgUi.Button(content, styleKey, click, toolTip);
        button.Padding = new Thickness(10, 4, 10, 4);
        button.MinHeight = 30;
        button.FontSize = 12.5;
        button.Margin = new Thickness(6, 0, 0, 0);
        return button;
    }

    private Style BuildComboHeaderItemStyle(string isHeaderProperty)
    {
        var baseStyle = (Style)FindResource(typeof(ComboBoxItem));
        var style = new Style(typeof(ComboBoxItem), baseStyle);
        var trigger = new DataTrigger
        {
            Binding = new Binding(isHeaderProperty),
            Value = true,
        };
        trigger.Setters.Add(new Setter(IsEnabledProperty, false));
        style.Triggers.Add(trigger);
        return style;
    }

    private static StackPanel MakeBuilderTitle(string title, string? subtitle = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(TsgUi.Text(title, 13, "TextPrimaryBrush", FontWeights.SemiBold));
        if (subtitle is not null)
        {
            var hint = TsgUi.Text(subtitle, 11.5, "TextTertiaryBrush");
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(hint);
        }

        return row;
    }

    private FrameworkElement BuildStepBuilder(MouseMacro macro, bool canEdit, bool stepLimitReached)
    {
        var builder = new StackPanel();

        // ===== 键盘步骤 =====
        var kbBlock = new StackPanel();
        kbBlock.Children.Add(MakeBuilderTitle("键盘"));

        var kbControls = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var kbItems = KeyboardComboItems.ToList();
        var kbCombo = new ComboBox
        {
            ItemsSource = kbItems,
            DisplayMemberPath = nameof(KeyboardComboItem.Text),
            Width = 168,
            IsEnabled = canEdit,
            ItemContainerStyle = BuildComboHeaderItemStyle(nameof(KeyboardComboItem.IsHeader)),
            ToolTip = "选择要添加的键盘按键",
        };
        var kbSelected = kbItems.FindIndex(item => !item.IsHeader && item.Usage == _selectedKbUsage);
        if (kbSelected < 0)
        {
            kbSelected = kbItems.FindIndex(item => !item.IsHeader && item.Usage == 0x04);
        }

        kbCombo.SelectedIndex = kbSelected;
        kbCombo.SelectionChanged += (_, _) =>
        {
            if (_suppress || !_loaded)
            {
                return;
            }

            if (kbCombo.SelectedItem is KeyboardComboItem { IsHeader: false } choice)
            {
                _selectedKbUsage = choice.Usage;
                _captureHint = "";
                UpdateKeyboardBuilderHint();
            }
        };
        kbControls.Children.Add(kbCombo);

        var captureButton = SmallButton(
            _capturingKeys ? "请按键盘…" : "按键录入",
            _capturingKeys ? "PrimaryButtonStyle" : "SecondaryButtonStyle",
            KeyboardCapture_Click,
            "直接按下键盘上的按键进行录入（Esc 取消）");
        captureButton.Margin = new Thickness(6, 0, 0, 0);
        captureButton.IsEnabled = canEdit;
        kbControls.Children.Add(captureButton);

        var addKbDown = SmallButton("添加按下", "SecondaryButtonStyle", (_, _) => AddKeyboardStep(true));
        addKbDown.IsEnabled = canEdit && !stepLimitReached;
        kbControls.Children.Add(addKbDown);

        var addKbUp = SmallButton("添加抬起", "SecondaryButtonStyle", (_, _) => AddKeyboardStep(false));
        addKbUp.IsEnabled = canEdit && !stepLimitReached;
        kbControls.Children.Add(addKbUp);

        kbBlock.Children.Add(kbControls);

        var kbHint = TsgUi.Hint("");
        kbHint.Margin = new Thickness(0, 6, 0, 0);
        kbBlock.Children.Add(kbHint);
        _kbHintBlock = kbHint;
        UpdateKeyboardBuilderHint();
        builder.Children.Add(kbBlock);

        builder.Children.Add(MakeBuilderDivider());

        // ===== 鼠标步骤 =====
        var mouseBlock = new StackPanel();
        mouseBlock.Children.Add(MakeBuilderTitle("鼠标"));

        var mouseControls = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var mouseButtons = TsgKeycodes.MouseMacroButtons.ToList();
        var mouseCombo = new ComboBox
        {
            ItemsSource = mouseButtons,
            DisplayMemberPath = nameof(MouseMacroButtonChoice.Label),
            Width = 150,
            IsEnabled = canEdit,
            ToolTip = "选择要添加的鼠标按键",
        };
        var mouseSelected = mouseButtons.FindIndex(button => button.Code == _selectedMouseCode);
        mouseCombo.SelectedIndex = mouseSelected >= 0 ? mouseSelected : 0;
        mouseCombo.SelectionChanged += (_, _) =>
        {
            if (_suppress || !_loaded)
            {
                return;
            }

            if (mouseCombo.SelectedItem is MouseMacroButtonChoice choice)
            {
                _selectedMouseCode = choice.Code;
                UpdateMouseBuilderHint();
            }
        };
        mouseControls.Children.Add(mouseCombo);

        var addMouseDown = SmallButton("添加按下", "SecondaryButtonStyle", (_, _) => AddMouseStep(true));
        addMouseDown.IsEnabled = canEdit && !stepLimitReached;
        mouseControls.Children.Add(addMouseDown);

        var addMouseUp = SmallButton("添加抬起", "SecondaryButtonStyle", (_, _) => AddMouseStep(false));
        addMouseUp.IsEnabled = canEdit && !stepLimitReached;
        mouseControls.Children.Add(addMouseUp);

        mouseBlock.Children.Add(mouseControls);

        var mouseHint = TsgUi.Hint("");
        mouseHint.Margin = new Thickness(0, 6, 0, 0);
        mouseBlock.Children.Add(mouseHint);
        _mouseHintBlock = mouseHint;
        UpdateMouseBuilderHint();
        builder.Children.Add(mouseBlock);

        builder.Children.Add(MakeBuilderDivider());

        // ===== 延时步骤 =====
        var delayBlock = new StackPanel();
        delayBlock.Children.Add(MakeBuilderTitle("延时", $"{TsgMacroUtils.DelayMinMs}–{TsgMacroUtils.DelayMaxMs} 毫秒"));

        var delayControls = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var delayBox = new TextBox
        {
            Text = _delayDraft,
            Width = 78,
            MaxLength = 5,
            TextAlignment = TextAlignment.Center,
            Padding = new Thickness(6, 4, 6, 4),
            MinHeight = 30,
            FontSize = 13,
            IsEnabled = canEdit,
            ToolTip = "要添加的延时毫秒数（0–60000）",
        };
        delayBox.SetResourceReference(Control.FontFamilyProperty, "MonoFontFamily");
        delayBox.TextChanged += (_, _) =>
        {
            if (_suppress)
            {
                return;
            }

            _delayDraft = delayBox.Text ?? "";
            if (_delayHint.Length > 0)
            {
                _delayHint = "";
                UpdateDelayBuilderHint();
            }
        };
        delayControls.Children.Add(delayBox);

        var delayUnit = TsgUi.Caption("毫秒");
        delayUnit.VerticalAlignment = VerticalAlignment.Center;
        delayUnit.Margin = new Thickness(6, 0, 0, 0);
        delayControls.Children.Add(delayUnit);

        var addDelay = SmallButton("添加延时", "SecondaryButtonStyle", AddDelay_Click);
        addDelay.IsEnabled = canEdit && !stepLimitReached;
        delayControls.Children.Add(addDelay);

        delayBlock.Children.Add(delayControls);

        var delayHint = TsgUi.Hint("");
        delayHint.Margin = new Thickness(0, 6, 0, 0);
        delayBlock.Children.Add(delayHint);
        _delayHintBlock = delayHint;
        UpdateDelayBuilderHint();
        builder.Children.Add(delayBlock);

        var box = new Border
        {
            Child = builder,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 12, 0, 0),
            BorderThickness = new Thickness(1),
        };
        box.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
        box.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeBrush");
        return box;
    }

    private Border MakeBuilderDivider()
    {
        var divider = new Border
        {
            Height = 1,
            Margin = new Thickness(0, 10, 0, 9),
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        divider.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        return divider;
    }

    private void UpdateKeyboardBuilderHint()
    {
        if (_kbHintBlock is null)
        {
            return;
        }

        if (_capturingKeys)
        {
            _kbHintBlock.Text = "请按下键盘按键（Esc 取消）";
            TsgUi.SetBrush(_kbHintBlock, "AccentTextBrush");
            return;
        }

        var label = TsgKeycodes.KeyboardLabelFromUsage(_selectedKbUsage);
        if (string.IsNullOrEmpty(_captureHint))
        {
            _kbHintBlock.Text = $"当前：{label}";
            TsgUi.SetBrush(_kbHintBlock, "TextTertiaryBrush");
        }
        else
        {
            _kbHintBlock.Text = _captureHint;
            TsgUi.SetBrush(_kbHintBlock, "TextSecondaryBrush");
        }
    }

    private void UpdateMouseBuilderHint()
    {
        if (_mouseHintBlock is null)
        {
            return;
        }

        _mouseHintBlock.Text = $"当前：{TsgKeycodes.MouseMacroButtonLabel(_selectedMouseCode)}";
    }

    private void UpdateDelayBuilderHint()
    {
        if (_delayHintBlock is null)
        {
            return;
        }

        _delayHintBlock.Text = _delayHint;
        _delayHintBlock.Visibility = _delayHint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_delayHint.Length > 0)
        {
            TsgUi.SetBrush(_delayHintBlock, "ErrorTextBrush");
        }
    }

    // ------------------------------------------------------------------ 步骤行

    private FrameworkElement BuildStepRow(string macroId, int index, int total, MacroStep step)
    {
        var canEdit = CanEdit;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var indexBlock = TsgUi.Text((index + 1).ToString("00", CultureInfo.InvariantCulture), 11.5, "TextTertiaryBrush");
        indexBlock.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFontFamily");
        indexBlock.VerticalAlignment = VerticalAlignment.Center;
        indexBlock.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(indexBlock, 0);
        grid.Children.Add(indexBlock);

        var kindBrush = step.Kind switch
        {
            MacroStepKind.Keyboard => "AccentTextBrush",
            MacroStepKind.Mouse => "WarningTextBrush",
            _ => "SuccessTextBrush",
        };
        var kindBlock = TsgUi.Text(TsgMacroUtils.StepKindLabel(step), 11.5, kindBrush, FontWeights.SemiBold);
        kindBlock.VerticalAlignment = VerticalAlignment.Center;
        kindBlock.Width = 30;
        Grid.SetColumn(kindBlock, 1);
        grid.Children.Add(kindBlock);

        FrameworkElement content;
        if (step.Kind == MacroStepKind.Delay)
        {
            var delayPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var delayBox = new TextBox
            {
                Text = step.DelayMs.ToString(CultureInfo.InvariantCulture),
                Width = 66,
                MaxLength = 5,
                TextAlignment = TextAlignment.Center,
                Padding = new Thickness(6, 2, 6, 2),
                MinHeight = 28,
                FontSize = 12.5,
                IsEnabled = canEdit,
                ToolTip = "这一步的延时毫秒数（0–60000）",
            };
            delayBox.SetResourceReference(Control.FontFamilyProperty, "MonoFontFamily");
            delayBox.TextChanged += (_, _) =>
            {
                if (_suppress)
                {
                    return;
                }

                var valid = TryParseDigitsForDelay(delayBox.Text, out var value);
                delayBox.SetResourceReference(Control.BorderBrushProperty, valid ? "ControlStrokeBrush" : "ErrorTextBrush");
                if (valid)
                {
                    CommitDelayStep(index, value);
                }
            };
            delayBox.LostFocus += (_, _) =>
            {
                if (_suppress)
                {
                    return;
                }

                CommitDelayBoxOnBlur(index, delayBox);
            };
            delayBox.PreviewKeyDown += (_, args) =>
            {
                if (args.Key != Key.Enter)
                {
                    return;
                }

                args.Handled = true;
                CommitDelayBoxOnBlur(index, delayBox);
                delayBox.SelectAll();
            };
            delayPanel.Children.Add(delayBox);
            var unit = TsgUi.Caption("毫秒");
            unit.VerticalAlignment = VerticalAlignment.Center;
            unit.Margin = new Thickness(6, 0, 0, 0);
            delayPanel.Children.Add(unit);
            content = delayPanel;
        }
        else
        {
            var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            copy.Children.Add(TsgUi.Text(TsgMacroUtils.StepDisplayLabel(step), 13, "TextPrimaryBrush", FontWeights.SemiBold, trim: true));
            content = copy;
        }

        Grid.SetColumn(content, 2);
        grid.Children.Add(content);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var stepIndex = index;
        var up = TsgUi.IconButton("\uE70E", $"第 {index + 1} 步上移", (_, _) => MoveStep(stepIndex, -1));
        up.IsEnabled = canEdit && index > 0;
        actions.Children.Add(up);
        var down = TsgUi.IconButton("\uE70D", $"第 {index + 1} 步下移", (_, _) => MoveStep(stepIndex, 1));
        down.IsEnabled = canEdit && index < total - 1;
        actions.Children.Add(down);
        var remove = TsgUi.IconButton("\uE74D", "删除这一步", (_, _) => RemoveStep(stepIndex));
        remove.IsEnabled = canEdit;
        actions.Children.Add(remove);
        Grid.SetColumn(actions, 3);
        grid.Children.Add(actions);

        var rowBorder = new Border
        {
            Child = grid,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 6, 4, 6),
            Margin = new Thickness(0, 0, 0, 4),
            BorderThickness = new Thickness(1),
        };
        rowBorder.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
        rowBorder.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeBrush");
        return rowBorder;
    }

    private static bool TryParseDigitsForDelay(string? text, out int value)
        => TryParseDigits(text, out value) && value >= TsgMacroUtils.DelayMinMs && value <= TsgMacroUtils.DelayMaxMs;

    /// <summary>延时步骤输入框失焦/回车：非法文本还原为当前值，越界值钳到 0–60000。</summary>
    private void CommitDelayBoxOnBlur(int stepIndex, TextBox box)
    {
        var macro = SelectedMacro;
        if (macro is null || stepIndex < 0 || stepIndex >= macro.Steps.Count || !CanEdit)
        {
            return;
        }

        var step = macro.Steps[stepIndex];
        if (step.Kind != MacroStepKind.Delay)
        {
            return;
        }

        var target = TryParseDigits(box.Text, out var parsed)
            ? TsgMacroUtils.ClampDelay(parsed)
            : step.DelayMs;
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

        box.SetResourceReference(Control.BorderBrushProperty, "ControlStrokeBrush");
        CommitDelayStep(stepIndex, target);
    }

    /// <summary>就地更新延时步骤的毫秒数（不重建编辑器，避免打断输入），并刷新占用条与校验。</summary>
    private void CommitDelayStep(int stepIndex, int value)
    {
        var macro = SelectedMacro;
        if (macro is null || !CanEdit || stepIndex < 0 || stepIndex >= macro.Steps.Count)
        {
            return;
        }

        var step = macro.Steps[stepIndex];
        if (step.Kind != MacroStepKind.Delay || step.DelayMs == value)
        {
            return;
        }

        step.DelayMs = value;
        step.Label = $"延时 {value} ms";
        Revalidate();
        ScheduleDraftSave();
        RenderValidationBanner();
        RenderBottomBar();
        RenderMacroUsage();
    }

    // ------------------------------------------------------------------ 编辑操作

    private void OnMacroTitleChanged(string macroId, TextBox box)
    {
        if (_suppress || !_loaded)
        {
            return;
        }

        var profile = Profile;
        var macro = profile?.Macros.FirstOrDefault(item => item.Id == macroId);
        if (profile is null || macro is null || !CanEdit)
        {
            return;
        }

        var title = box.Text ?? "";
        if (title.Length > 40)
        {
            title = title[..40];
        }

        if (macro.Title == title)
        {
            return;
        }

        macro.Title = title;
        var trimmed = title.Trim();
        var label = trimmed.Length > 0 ? trimmed : "未命名宏";
        foreach (var binding in profile.Bindings)
        {
            if (binding.MacroId == macroId || binding.ActionId == $"macro:{macroId}")
            {
                binding.Label = label;
            }
        }

        AfterEdit(EditScope.MacroTitle);
    }

    private void AddMacro()
    {
        var profile = Profile;
        if (profile is null || !CanEdit)
        {
            return;
        }

        if (profile.Macros.Count >= TsgMacroUtils.MaxMacros)
        {
            _context.Notify($"最多只能创建 {TsgMacroUtils.MaxMacros} 个宏，请先删除不需要的宏。", NotificationLevel.Error);
            return;
        }

        var macro = TsgMacroUtils.CreateEmptyMacro(profile.Macros);
        profile.Macros.Add(macro);
        _selectedMacroId = macro.Id;
        _capturingKeys = false;
        _captureHint = "";
        _delayHint = "";
        _selectedTab = "macros";
        _suppress = true;
        try
        {
            TabMacros.IsChecked = true;
        }
        finally
        {
            _suppress = false;
        }

        RenderTabsVisibility();
        AfterEdit(EditScope.MacroList | EditScope.MacroEditor | EditScope.Bindings);
    }

    private void AddMacro_Click(object sender, RoutedEventArgs e) => AddMacro();

    private void ClearMacroSteps(string macroId)
    {
        var macro = Profile?.Macros.FirstOrDefault(item => item.Id == macroId);
        if (macro is null || !CanEdit)
        {
            return;
        }

        if (macro.Steps.Count > 0)
        {
            var name = string.IsNullOrEmpty(macro.Title) ? "未命名宏" : macro.Title;
            if (!Confirm($"确定清空“{name}”里的全部步骤吗？"))
            {
                return;
            }
        }

        macro.Steps.Clear();
        _capturingKeys = false;
        _captureHint = "";
        AfterEdit(EditScope.MacroEditor);
    }

    private void DeleteMacro(string macroId)
    {
        var profile = Profile;
        if (profile is null || !CanEdit)
        {
            return;
        }

        var target = profile.Macros.FirstOrDefault(item => item.Id == macroId);
        if (target is null)
        {
            return;
        }

        var affected = profile.Bindings
            .Where(binding => binding.MacroId == macroId || binding.ActionId == $"macro:{macroId}")
            .ToList();
        var trimmed = target.Title.Trim();
        var name = trimmed.Length > 0 ? trimmed : "未命名宏";
        var disabled = TsgActions.Disabled;
        var extra = affected.Count > 0
            ? $"\n\n{string.Join("、", affected.Select(binding => TsgConstants.ButtonName(binding.Index)))} 正在使用它，删除后会变为「{disabled.Label}」。"
            : "";
        if (!Confirm($"确定删除宏“{name}”吗？{extra}"))
        {
            return;
        }

        var remaining = profile.Macros.Where(macro => macro.Id != macroId).Select(macro => macro.Clone()).ToList();
        var bindings = new List<KeyBinding>();
        foreach (var binding in profile.Bindings)
        {
            if (binding.MacroId != macroId && binding.ActionId != $"macro:{macroId}")
            {
                bindings.Add(binding);
                continue;
            }

            bindings.Add(new KeyBinding
            {
                Index = binding.Index,
                ActionId = disabled.Id,
                Type = disabled.Type,
                Code1 = disabled.Code1,
                Code2 = disabled.Code2,
                Code3 = disabled.Code3,
                Label = disabled.Label,
            });
        }

        profile.Macros = remaining;
        profile.Bindings = TsgMacroUtils.SyncMacroBindingSlots(bindings, remaining);
        if (_selectedMacroId == macroId || _selectedMacroId is null)
        {
            _selectedMacroId = remaining.FirstOrDefault()?.Id;
        }

        _capturingKeys = false;
        _captureHint = "";
        AfterEdit(EditScope.MacroList | EditScope.MacroEditor | EditScope.Bindings);
    }

    private void KeyboardCapture_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEdit)
        {
            return;
        }

        _capturingKeys = !_capturingKeys;
        _captureHint = "";
        RenderMacroEditor();
    }

    private void AddKeyboardStep(bool down)
    {
        AppendStep(TsgMacroUtils.CreateKeyboardStep(_selectedKbUsage, down));
    }

    private void AddMouseStep(bool down)
    {
        AppendStep(TsgMacroUtils.CreateMouseStep(_selectedMouseCode, down));
    }

    private void AppendStep(MacroStep step)
    {
        var macro = SelectedMacro;
        if (macro is null || !CanEdit || macro.Steps.Count >= TsgMacroUtils.MaxMacroSteps)
        {
            return;
        }

        macro.Steps.Add(step);
        AfterEdit(EditScope.MacroEditor);
    }

    private void AddDelay_Click(object sender, RoutedEventArgs e)
    {
        var macro = SelectedMacro;
        if (macro is null || !CanEdit || macro.Steps.Count >= TsgMacroUtils.MaxMacroSteps)
        {
            return;
        }

        var trimmed = (_delayDraft ?? "").Trim();
        if (!TryParseDigits(trimmed, out var parsed))
        {
            _delayHint = $"请输入 {TsgMacroUtils.DelayMinMs}–{TsgMacroUtils.DelayMaxMs} 毫秒";
            UpdateDelayBuilderHint();
            return;
        }

        var delay = TsgMacroUtils.ClampDelay(parsed);
        _delayDraft = delay.ToString(CultureInfo.InvariantCulture);
        _delayHint = "";
        macro.Steps.Add(TsgMacroUtils.CreateDelayStep(delay));
        AfterEdit(EditScope.MacroEditor);
    }

    private void MoveStep(int index, int offset)
    {
        var macro = SelectedMacro;
        if (macro is null || !CanEdit)
        {
            return;
        }

        var target = index + offset;
        if (index < 0 || index >= macro.Steps.Count || target < 0 || target >= macro.Steps.Count)
        {
            return;
        }

        var moved = macro.Steps[index];
        macro.Steps.RemoveAt(index);
        macro.Steps.Insert(target, moved);
        AfterEdit(EditScope.MacroEditor);
    }

    private void RemoveStep(int index)
    {
        var macro = SelectedMacro;
        if (macro is null || !CanEdit || index < 0 || index >= macro.Steps.Count)
        {
            return;
        }

        macro.Steps.RemoveAt(index);
        AfterEdit(EditScope.MacroEditor);
    }

    // ------------------------------------------------------------------ 按键录入（窗口级捕获）

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_capturingKeys)
        {
            return;
        }

        if (!_loaded || _state is null || !CanEdit)
        {
            _capturingKeys = false;
            return;
        }

        e.Handled = true;

        var key = e.Key is Key.System or Key.ImeProcessed or Key.DeadCharProcessed ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            _capturingKeys = false;
            _captureHint = "已取消按键录入";
            RenderMacroEditor();
            return;
        }

        var usage = WpfKeyToUsage(key);
        if (usage is null)
        {
            _captureHint = "不支持此按键";
            UpdateKeyboardBuilderHint();
            return;
        }

        _selectedKbUsage = usage.Value;
        _capturingKeys = false;
        _captureHint = $"已录入：{TsgKeycodes.KeyboardLabelFromUsage(usage.Value)}";
        RenderMacroEditor();
    }

    private static int? WpfKeyToUsage(Key key) => key switch
    {
        >= Key.A and <= Key.Z => 0x04 + ((int)key - (int)Key.A),
        Key.D0 => 0x27,
        >= Key.D1 and <= Key.D9 => 0x1e + ((int)key - (int)Key.D1),
        >= Key.F1 and <= Key.F12 => 0x3a + ((int)key - (int)Key.F1),
        >= Key.F13 and <= Key.F24 => 0x68 + ((int)key - (int)Key.F13),
        >= Key.NumPad1 and <= Key.NumPad9 => 0x59 + ((int)key - (int)Key.NumPad1),
        Key.NumPad0 => 0x62,
        Key.Enter => 0x28,
        Key.Escape => 0x29,
        Key.Back => 0x2a,
        Key.Tab => 0x2b,
        Key.Space => 0x2c,
        Key.OemMinus => 0x2d,
        Key.OemPlus => 0x2e,
        Key.OemOpenBrackets => 0x2f,
        Key.OemCloseBrackets => 0x30,
        Key.OemPipe => 0x31,
        Key.OemSemicolon => 0x33,
        Key.OemQuotes => 0x34,
        Key.OemTilde => 0x35,
        Key.OemComma => 0x36,
        Key.OemPeriod => 0x37,
        Key.OemQuestion => 0x38,
        Key.CapsLock => 0x39,
        Key.PrintScreen => 0x46,
        Key.Scroll => 0x47,
        Key.Pause => 0x48,
        Key.Insert => 0x49,
        Key.Home => 0x4a,
        Key.PageUp => 0x4b,
        Key.Delete => 0x4c,
        Key.End => 0x4d,
        Key.PageDown => 0x4e,
        Key.Right => 0x4f,
        Key.Left => 0x50,
        Key.Down => 0x51,
        Key.Up => 0x52,
        Key.NumLock => 0x53,
        Key.Divide => 0x54,
        Key.Multiply => 0x55,
        Key.Subtract => 0x56,
        Key.Add => 0x57,
        Key.Oem102 => 0x64,
        Key.Apps => 0x65,
        Key.LeftCtrl => 0xe0,
        Key.LeftShift => 0xe1,
        Key.LeftAlt => 0xe2,
        Key.LWin => 0xe3,
        Key.RightCtrl => 0xe4,
        Key.RightShift => 0xe5,
        Key.RightAlt => 0xe6,
        Key.RWin => 0xe7,
        _ => null,
    };
}
