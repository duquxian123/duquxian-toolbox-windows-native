using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DuquxianToolbox.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Views;

/// <summary>
/// 「按键映射」分区顶部的按键预设条：固定三个槽位。
/// 点左侧名称区把整套 8 键映射载入当前草稿（仍需点「写入设备」才生效）；
/// 右侧两个图标按钮分别用于重命名预设（内联输入）和把当前 8 键草稿存入该槽位（覆盖原内容）。
/// </summary>
public partial class Tsg809View
{
    /// <summary>预设数据缓存；每次保存成功后用服务返回的归一化列表替换。</summary>
    private List<MousePreset>? _presets;

    /// <summary>当前正在内联重命名的槽位下标（0..2）；-1 表示未在编辑。</summary>
    private int _presetEditingSlot = -1;

    /// <summary>预设保存串行化：改名与“存入当前配置”都整表保存，避免连续操作时后一次用旧快照覆盖前一次。</summary>
    private readonly SemaphoreSlim _presetSaveGate = new(1, 1);

    // ================================================================== 渲染

    /// <summary>
    /// 重建顶部三个预设槽位卡片。
    /// 若正在内联重命名且仍然可编辑，则跳过重建，避免外部刷新（RenderAll / AfterEdit）吞掉输入；
    /// 只有主动开始重命名时才用 <paramref name="rebuildWhileEditing"/> 强制重建出输入框。
    /// </summary>
    private void RenderPresetBar(bool rebuildWhileEditing = false)
    {
        if (_service is null || _state is null)
        {
            _presets = null;
            _presetEditingSlot = -1;
            PresetSlotsPanel.Children.Clear();
            return;
        }

        if (_presets is null)
        {
            _presets = _service.GetPresets();
        }

        if (_presets is null || _presets.Count != TsgPresets.SlotCount)
        {
            _presets = TsgPresets.Normalize(_presets);
        }

        var canEdit = CanEdit;
        if (_presetEditingSlot >= 0 && !rebuildWhileEditing)
        {
            if (canEdit)
            {
                return;
            }

            // 编辑期间失去编辑权限（忙 / 加载失败等）：取消编辑并重建为禁用态。
            _presetEditingSlot = -1;
        }

        PresetSlotsPanel.Children.Clear();
        var count = Math.Min(TsgPresets.SlotCount, _presets.Count);
        for (var slot = 0; slot < count; slot++)
        {
            PresetSlotsPanel.Children.Add(BuildPresetCard(slot, _presets[slot], canEdit, slot == count - 1));
        }
    }

    /// <summary>槽位显示名：空名回退到该槽位的默认名。</summary>
    private string PresetSlotName(int slot)
    {
        if (_presets is not null && slot >= 0 && slot < _presets.Count)
        {
            var name = _presets[slot].Name;
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }

        return TsgPresets.DefaultName(slot);
    }

    /// <summary>构建单个预设槽位卡片：左侧套用区（或重命名输入框）+ 右侧重命名 / 覆盖保存图标。</summary>
    private FrameworkElement BuildPresetCard(int slot, MousePreset preset, bool canEdit, bool isLast)
    {
        // 闭包局部变量：保证事件回调用的是槽位下标，而不是可能变化的循环变量或旧对象引用。
        var slotIndex = slot;
        var name = string.IsNullOrWhiteSpace(preset.Name) ? TsgPresets.NormalizeName(preset.Name, slotIndex) : preset.Name;

        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 0, isLast ? 0 : 8, 0),
            MinHeight = 50,
            BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true,
            Opacity = canEdit ? 1.0 : 0.5,
        };
        card.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeBrush");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        FrameworkElement left;
        if (slotIndex == _presetEditingSlot)
        {
            left = BuildPresetNameEditor(slotIndex, name);
        }
        else
        {
            left = BuildPresetApplyArea(slotIndex, name, card, canEdit);
        }

        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        };

        var renameButton = TsgUi.IconButton("\uE70F", "重命名预设", (_, _) => BeginRenamePreset(slotIndex));
        renameButton.IsEnabled = canEdit;
        actions.Children.Add(renameButton);

        var saveButton = TsgUi.IconButton(
            "\uE74E",
            "把当前 8 个按键的映射存入此预设（会覆盖原内容）",
            (_, _) => _ = SavePresetFromCurrentAsync(slotIndex));
        saveButton.IsEnabled = canEdit;
        actions.Children.Add(saveButton);

        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        card.Child = grid;
        return card;
    }

    /// <summary>左侧“点击套用”区域：显示预设名 + 小字提示；悬停高亮整张卡片，点击即载入预设。</summary>
    private FrameworkElement BuildPresetApplyArea(int slot, string name, Border card, bool canEdit)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameBlock = TsgUi.Text(name, 13, "TextPrimaryBrush", FontWeights.SemiBold, trim: true);
        nameBlock.ToolTip = name;
        text.Children.Add(nameBlock);

        var hint = TsgUi.Text(canEdit ? "点击套用" : "暂不可用", 11, "TextTertiaryBrush", trim: true);
        hint.Margin = new Thickness(0, 1, 0, 0);
        text.Children.Add(hint);

        var area = new Border
        {
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(11, 6, 4, 6),
            Cursor = canEdit ? Cursors.Hand : Cursors.Arrow,
            Child = text,
            ToolTip = canEdit
                ? $"点击载入预设「{name}」（只替换界面草稿，写入设备后才生效）"
                : $"预设「{name}」（当前不可编辑）",
        };

        if (canEdit)
        {
            area.MouseEnter += (_, _) =>
            {
                card.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundHoverBrush");
                card.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeHoverBrush");
            };
            area.MouseLeave += (_, _) =>
            {
                card.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
                card.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeBrush");
            };
            area.MouseLeftButtonUp += (_, args) =>
            {
                args.Handled = true;
                ApplyPreset(slot);
            };
        }

        return area;
    }

    /// <summary>内联重命名输入框：回车或失焦提交，Esc 取消；防止回车后失焦重复提交。</summary>
    private FrameworkElement BuildPresetNameEditor(int slot, string currentName)
    {
        var slotIndex = slot;
        var box = new TextBox
        {
            Text = currentName,
            MaxLength = TsgPresets.MaxNameLength,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(8, 7, 4, 7),
            MinHeight = 30,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"预设名称（最多 {TsgPresets.MaxNameLength} 个字符，回车保存，Esc 取消）",
        };

        // 本次编辑会话是否已结束（提交或取消）：回车提交后控件移出视觉树还会触发 LostFocus，靠它忽略。
        var editingDone = false;

        void CloseEditor(bool commit)
        {
            if (editingDone)
            {
                return;
            }

            editingDone = true;

            if (_presetEditingSlot != slotIndex)
            {
                // 已被外部刷新取消（例如进入忙碌态）：不保存，也不再重建。
                return;
            }

            _presetEditingSlot = -1;

            if (!commit || !CanEdit)
            {
                RenderPresetBar();
                return;
            }

            var normalized = TsgPresets.NormalizeName(box.Text, slotIndex);
            if (normalized == currentName)
            {
                RenderPresetBar();
                return;
            }

            // 先退出编辑态重建面板，再异步保存；保存完成后会再刷新一次。
            RenderPresetBar();
            _ = CommitPresetRenameAsync(slotIndex, normalized);
        }

        box.Loaded += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        box.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                args.Handled = true;
                CloseEditor(commit: true);
            }
            else if (args.Key == Key.Escape)
            {
                args.Handled = true;
                CloseEditor(commit: false);
            }
        };
        box.LostFocus += (_, _) => CloseEditor(commit: true);

        return box;
    }

    // ================================================================== 交互

    /// <summary>点击套用区：把预设里的 8 个按键换进当前草稿并局部刷新（不写设备、不弹确认框）。</summary>
    private void ApplyPreset(int slot)
    {
        if (!CanEdit || _presetEditingSlot >= 0)
        {
            return;
        }

        var profile = Profile;
        var presets = _presets;
        if (profile is null || presets is null || slot < 0 || slot >= presets.Count)
        {
            return;
        }

        var preset = presets[slot];
        var name = PresetSlotName(slot);
        var result = TsgPresets.ApplyToProfile(profile, preset);
        AfterEdit(EditScope.Bindings);
        var effectHint = CanWrite ? "确认后点「写入设备」生效" : "连接鼠标后点「写入设备」生效";

        if (result.SkippedIndices.Count == 0)
        {
            _context.Notify(
                $"已载入预设「{name}」：{result.AppliedCount} 个按键已替换，{effectHint}",
                NotificationLevel.Success);
            return;
        }

        // 有按键被跳过：说明原因（对应宏已被删除），把被跳过的按键列出来，不猜、不乱填。
        var skippedNames = string.Join("、", result.SkippedIndices.Select(TsgConstants.ButtonName));
        var message = result.AppliedCount > 0
            ? $"已载入预设「{name}」：{result.AppliedCount} 个按键已替换；以下按键绑定的宏已删除，保持原样：{skippedNames}。{effectHint}"
            : $"未载入预设「{name}」中的任何按键：以下按键绑定的宏已删除，保持原样：{skippedNames}";
        _context.Notify(message, NotificationLevel.Warning);
    }

    /// <summary>点重命名图标：把该槽位左侧切成内联输入框（正在编辑其它槽位时忽略）。</summary>
    private void BeginRenamePreset(int slot)
    {
        if (!CanEdit || _presets is null || _presetEditingSlot >= 0 || slot < 0 || slot >= _presets.Count)
        {
            return;
        }

        _presetEditingSlot = slot;
        RenderPresetBar(rebuildWhileEditing: true);
    }

    /// <summary>提交重命名：克隆列表改槽位名 → 保存；失败提示并恢复服务里的预设。</summary>
    private async Task CommitPresetRenameAsync(int slot, string name)
    {
        try
        {
            await _presetSaveGate.WaitAsync();
            try
            {
                var service = _service;
                var current = _presets;
                if (service is null || current is null || slot < 0 || slot >= current.Count)
                {
                    return;
                }

                var updated = current.Select(preset => preset.Clone()).ToList();
                updated[slot].Name = name;
                var saved = await service.SavePresetsAsync(updated);
                _presets = saved;
                _context.Notify($"预设已改名为「{name}」", NotificationLevel.Success);
            }
            finally
            {
                _presetSaveGate.Release();
            }
        }
        catch (Exception error)
        {
            _context.Log.Warn("保存预设失败", new { slot, name }, error);
            _context.Notify($"保存预设失败：{error.Message}", NotificationLevel.Error);
            try
            {
                _presets = _service?.GetPresets() ?? _presets;
            }
            catch
            {
                // 读回失败时保留内存里的旧预设，不打断界面。
            }
        }
        finally
        {
            if (_loaded)
            {
                RenderPresetBar();
            }
        }
    }

    /// <summary>点保存图标：确认后把当前草稿里的 8 个按键（含宏绑定）存入该槽位，覆盖原内容。</summary>
    private async Task SavePresetFromCurrentAsync(int slot)
    {
        try
        {
            if (!CanEdit || _service is null || Profile is null || _presets is null || slot < 0 || slot >= _presets.Count)
            {
                return;
            }

            var name = PresetSlotName(slot);
            if (!Confirm($"把当前 8 个按键的映射存入「{name}」吗？\n\n该预设原有内容会被覆盖。"))
            {
                return;
            }

            // 与重命名共用同一把保存锁，并在锁内取最新的 _presets 与当前草稿，避免用旧快照覆盖另一次保存。
            await _presetSaveGate.WaitAsync();
            try
            {
                var service = _service;
                var profile = Profile;
                var latest = _presets;
                if (service is null || profile is null || latest is null || slot < 0 || slot >= latest.Count)
                {
                    return;
                }

                var snapshot = TsgPresets.CaptureFromProfile(profile, latest[slot].Name);
                var updated = latest.Select(preset => preset.Clone()).ToList();
                updated[slot] = snapshot;
                var saved = await service.SavePresetsAsync(updated);
                _presets = saved;
                var savedName = slot < saved.Count ? saved[slot].Name : name;
                _context.Notify($"已把当前按键映射存入预设「{savedName}」", NotificationLevel.Success);
            }
            finally
            {
                _presetSaveGate.Release();
            }
        }
        catch (Exception error)
        {
            _context.Log.Warn("保存预设失败", new { slot }, error);
            _context.Notify($"保存预设失败：{error.Message}", NotificationLevel.Error);
            try
            {
                _presets = _service?.GetPresets() ?? _presets;
            }
            catch
            {
                // 读回失败时保留内存里的旧预设，不打断界面。
            }
        }
        finally
        {
            if (_loaded)
            {
                RenderPresetBar();
            }
        }
    }
}
