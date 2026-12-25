using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using DuquxianToolbox.Plugin.MouseTsg809.Core;
using DuquxianToolbox.Plugin.MouseTsg809.Models;

namespace DuquxianToolbox.Plugin.MouseTsg809.Views;

/// <summary>
/// 「按键映射」左侧的鼠标俯视示意图：9 个物理按键都是可点击的热区（悬停 / 选中高亮），
/// 每个按键旁有一枚叫出标签（物理按键名 + 当前动作），并用细引线指向鼠标上的对应位置。
/// 示意图只用 WPF 矢量图形绘制，颜色全部取自主题调色板（或本视图内定义的红色小键笔刷）。
/// </summary>
public partial class Tsg809View
{
    private const double DiagramWidth = 336;
    private const double DiagramHeight = 456;
    private const double DiagramChipHeight = 38;

    private sealed class DiagramVisual
    {
        public int Index;
        public Shape Region = null!;
        public TextBlock? ChipTitle;
        public Border Chip = null!;
        public Line Leader = null!;
        public Ellipse Anchor = null!;
        public bool AccentKey;
        public bool Locked;
        public readonly List<Shape> Glyphs = [];
    }

    private readonly List<DiagramVisual> _diagramVisuals = [];
    private int _hoverBindingIndex = -1;
    private TextBlock? _diagramLockGlyph;

    // ---- 鼠标几何（俯视图，按键在上、侧键在左；坐标基于 336×456 画布） ----
    private const string MouseBodyPath =
        "M 168,16 C 120,16 91,42 89,98 C 87,162 84,222 88,292 C 92,368 116,446 168,446 "
        + "C 220,446 244,368 248,292 C 252,222 249,162 247,98 C 245,42 216,16 168,16 Z";

    private const string LeftButtonPath =
        "M 158,16 C 120,17 92,42 89,98 L 89,120 Q 89,128 97,128 L 134,128 "
        + "Q 146,128 150,112 C 152,98 150,70 150,42 L 158,16 Z";

    private const string RightButtonPath =
        "M 178,16 C 216,17 244,42 247,98 L 247,120 Q 247,128 239,128 L 202,128 "
        + "Q 190,128 186,112 C 184,98 186,70 186,42 L 178,16 Z";

    private const string WheelUpZonePath =
        "M 154,41 Q 154,28 167,28 L 169,28 Q 182,28 182,41 L 182,52 L 154,52 Z";

    private const string WheelDownZonePath =
        "M 154,76 L 182,76 L 182,87 Q 182,100 169,100 L 167,100 Q 154,100 154,87 Z";

    // ------------------------------------------------------------------ 构建

    private void RenderBindingDiagram()
    {
        var profile = Profile;
        if (profile is null)
        {
            return;
        }

        _diagramVisuals.Clear();
        _diagramLockGlyph = null;
        _hoverBindingIndex = -1;

        var modified = profile.Bindings.Count(IsBindingModified);
        BindingSummaryText.Text = modified > 0
            ? $"点击按键进行设置 · 已修改 {modified} 项"
            : "点击按键进行设置";

        var canvas = new Canvas
        {
            Width = DiagramWidth,
            Height = DiagramHeight,
            Background = Brushes.Transparent,
            ClipToBounds = false,
            HorizontalAlignment = HorizontalAlignment.Left,
        };

        // 1) 鼠标主体轮廓（不可点击，只作背景）
        var body = new Path { Data = Geometry.Parse(MouseBodyPath), IsHitTestVisible = false, Focusable = false };
        body.SetResourceReference(Shape.FillProperty, "ControlBackgroundBrush");
        body.SetResourceReference(Shape.StrokeProperty, "ControlStrokeBrush");
        body.StrokeThickness = 1.2;
        canvas.Children.Add(body);

        // 2) 左右主按键
        AddDiagramItem(canvas, 0, new Path { Data = Geometry.Parse(LeftButtonPath) },
            locked: true, accentKey: false, wheelZone: false,
            chipLeft: 0, chipTop: 22, chipWidth: 78, anchorX: 106, anchorY: 41);
        AddDiagramItem(canvas, 1, new Path { Data = Geometry.Parse(RightButtonPath) },
            locked: false, accentKey: false, wheelZone: false,
            chipLeft: 254, chipTop: 22, chipWidth: 82, anchorX: 228, anchorY: 41);

        // 3) 左侧两个侧键（左侧键 2 靠前/上，左侧键 1 靠后/下）
        AddDiagramItem(canvas, 4, new Rectangle { Width = 30, Height = 38, RadiusX = 10, RadiusY = 10 },
            locked: false, accentKey: false, wheelZone: false,
            chipLeft: 0, chipTop: 160, chipWidth: 78, anchorX: 71, anchorY: 179,
            regionLeft: 70, regionTop: 160);
        AddDiagramItem(canvas, 3, new Rectangle { Width = 30, Height = 38, RadiusX = 10, RadiusY = 10 },
            locked: false, accentKey: false, wheelZone: false,
            chipLeft: 0, chipTop: 204, chipWidth: 78, anchorX: 71, anchorY: 223,
            regionLeft: 70, regionTop: 204);

        // 4) 滚轮：上滚 / 按压 / 下滚 三个热区
        var wheelUp = AddDiagramItem(canvas, 6, new Path { Data = Geometry.Parse(WheelUpZonePath) },
            locked: false, accentKey: false, wheelZone: true,
            chipLeft: 254, chipTop: 65, chipWidth: 82, anchorX: 182, anchorY: 40);
        var wheelPress = AddDiagramItem(canvas, 2, new Rectangle { Width = 28, Height = 24 },
            locked: false, accentKey: false, wheelZone: true,
            chipLeft: 254, chipTop: 108, chipWidth: 82, anchorX: 182, anchorY: 64,
            regionLeft: 154, regionTop: 52);
        var wheelDown = AddDiagramItem(canvas, 7, new Path { Data = Geometry.Parse(WheelDownZonePath) },
            locked: false, accentKey: false, wheelZone: true,
            chipLeft: 254, chipTop: 151, chipWidth: 82, anchorX: 182, anchorY: 88);

        // 5) 滚轮后方两颗红色小键
        AddDiagramItem(canvas, 5, new Rectangle { Width = 20, Height = 14, RadiusX = 7, RadiusY = 7 },
            locked: false, accentKey: true, wheelZone: false,
            chipLeft: 254, chipTop: 194, chipWidth: 82, anchorX: 178, anchorY: 113,
            regionLeft: 158, regionTop: 106);
        AddDiagramItem(canvas, 8, new Rectangle { Width = 20, Height = 14, RadiusX = 7, RadiusY = 7 },
            locked: false, accentKey: true, wheelZone: false,
            chipLeft: 254, chipTop: 237, chipWidth: 82, anchorX: 178, anchorY: 133,
            regionLeft: 158, regionTop: 126);

        // 6) 鼠标左键的锁图标（画在按键内部，表示锁定）
        _diagramLockGlyph = TsgUi.Icon("\uE72E", 17, "TextTertiaryBrush");
        _diagramLockGlyph.IsHitTestVisible = false;
        Canvas.SetLeft(_diagramLockGlyph, 109);
        Canvas.SetTop(_diagramLockGlyph, 63);
        canvas.Children.Add(_diagramLockGlyph);

        // 7) 滚轮轮廓与提示图形（▲ / 按压圆环 / ▼）
        var wheelOutline = new Rectangle
        {
            Width = 28,
            Height = 72,
            RadiusX = 13,
            RadiusY = 13,
            IsHitTestVisible = false,
            Focusable = false,
        };
        wheelOutline.SetResourceReference(Shape.StrokeProperty, "ControlStrokeHoverBrush");
        wheelOutline.StrokeThickness = 1.2;
        Canvas.SetLeft(wheelOutline, 154);
        Canvas.SetTop(wheelOutline, 28);
        canvas.Children.Add(wheelOutline);

        var upGlyph = MakeChevron(new(162, 44), new(168, 37.5), new(174, 44));
        var pressRing = new Ellipse { Width = 10, Height = 10, StrokeThickness = 1.7, IsHitTestVisible = false };
        Canvas.SetLeft(pressRing, 163);
        Canvas.SetTop(pressRing, 59);
        var pressDot = new Ellipse { Width = 3.6, Height = 3.6, IsHitTestVisible = false };
        pressDot.SetResourceReference(Shape.FillProperty, "TextSecondaryBrush");
        Canvas.SetLeft(pressDot, 166.2);
        Canvas.SetTop(pressDot, 62.2);
        var downGlyph = MakeChevron(new(162, 84), new(168, 90.5), new(174, 84));
        canvas.Children.Add(upGlyph);
        canvas.Children.Add(pressRing);
        canvas.Children.Add(pressDot);
        canvas.Children.Add(downGlyph);
        wheelUp.Glyphs.Add(upGlyph);
        wheelPress.Glyphs.Add(pressRing);
        wheelDown.Glyphs.Add(downGlyph);

        // 8) 引线、锚点与叫出标签（画在最上层，保证跨过主按键时仍清晰）
        foreach (var visual in _diagramVisuals)
        {
            canvas.Children.Add(visual.Leader);
            canvas.Children.Add(visual.Anchor);
            canvas.Children.Add(visual.Chip);
        }

        BindingDiagramHost.Child = canvas;
        RefreshDiagramVisuals();
    }


    private static Polyline MakeChevron(Point start, Point middle, Point end)
    {
        var glyph = new Polyline
        {
            Points = new PointCollection { start, middle, end },
            StrokeThickness = 1.7,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
            Focusable = false,
        };
        return glyph;
    }

    private DiagramVisual AddDiagramItem(
        Canvas canvas,
        int index,
        Shape region,
        bool locked,
        bool accentKey,
        bool wheelZone,
        double chipLeft,
        double chipTop,
        double chipWidth,
        double anchorX,
        double anchorY,
        double regionLeft = 0,
        double regionTop = 0)
    {
        var profile = Profile!;
        var binding = FindBinding(index);
        var name = SlotTitle(index);
        var label = binding is null
            ? new CurrentLabelResult("未配置", false, false)
            : TsgMacroUtils.CurrentLabel(binding, profile.Macros);
        var actionText = label.MissingMacro ? "宏不存在" : label.Label;
        var actionBrushKey = label.MissingMacro
            ? "ErrorTextBrush"
            : binding is not null && TsgMacroUtils.IsDisabledBinding(binding) ? "TextTertiaryBrush" : "TextPrimaryBrush";
        var tooltip = locked ? $"{name}：{actionText}（已锁定）" : $"{name}：{actionText}";

        // ---- 热区 ----
        region.Focusable = false;
        region.Cursor = locked ? Cursors.Arrow : Cursors.Hand;
        region.ToolTip = tooltip;
        region.StrokeLineJoin = PenLineJoin.Round;
        if (accentKey)
        {
            region.SetResourceReference(Shape.FillProperty, "DiagramRedKeyBrush");
            region.SetResourceReference(Shape.StrokeProperty, "DiagramRedKeyStrokeBrush");
            region.StrokeThickness = 1;
        }
        else
        {
            region.Fill = Brushes.Transparent;
            region.SetResourceReference(Shape.StrokeProperty, "ControlStrokeHoverBrush");
            region.StrokeThickness = 1.2;
        }

        Canvas.SetLeft(region, regionLeft);
        Canvas.SetTop(region, regionTop);
        canvas.Children.Add(region);

        // ---- 叫出标签（物理按键名 + 当前动作） ----
        var chipStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        TextBlock? lockBlock = null;
        if (locked)
        {
            lockBlock = TsgUi.Icon("\uE72E", 9.5, "TextTertiaryBrush");
            lockBlock.Margin = new Thickness(0, 0, 4, 0);
            lockBlock.VerticalAlignment = VerticalAlignment.Center;
            titleRow.Children.Add(lockBlock);
        }

        var titleBlock = TsgUi.Text(name, 10.5, "TextSecondaryBrush");
        titleBlock.VerticalAlignment = VerticalAlignment.Center;
        titleRow.Children.Add(titleBlock);
        chipStack.Children.Add(titleRow);

        var actionBlock = TsgUi.Text(actionText, 11.5, actionBrushKey, FontWeights.SemiBold, trim: true);
        actionBlock.Margin = new Thickness(0, 1, 0, 0);
        chipStack.Children.Add(actionBlock);

        var chip = new Border
        {
            Width = chipWidth,
            Height = DiagramChipHeight,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 2, 7, 2),
            BorderThickness = new Thickness(1),
            Child = chipStack,
            Cursor = locked ? Cursors.Arrow : Cursors.Hand,
            ToolTip = tooltip,
            SnapsToDevicePixels = true,
        };
        chip.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
        chip.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeBrush");
        Canvas.SetLeft(chip, chipLeft);
        Canvas.SetTop(chip, chipTop);

        // ---- 引线与锚点 ----
        var chipCenterY = chipTop + DiagramChipHeight / 2;
        var chipOnRight = chipLeft > DiagramWidth / 2;
        var leader = new Line
        {
            X1 = chipOnRight ? anchorX : chipLeft + chipWidth,
            Y1 = chipOnRight ? anchorY : chipCenterY,
            X2 = chipOnRight ? chipLeft : anchorX,
            Y2 = chipOnRight ? chipCenterY : anchorY,
            IsHitTestVisible = false,
            SnapsToDevicePixels = true,
        };
        leader.SetResourceReference(Shape.StrokeProperty, "TextTertiaryBrush");
        leader.StrokeThickness = 1;
        leader.Opacity = 0.7;

        var anchor = new Ellipse { Width = 5, Height = 5, IsHitTestVisible = false, SnapsToDevicePixels = true };
        anchor.SetResourceReference(Shape.FillProperty, "TextTertiaryBrush");
        Canvas.SetLeft(anchor, anchorX - 2.5);
        Canvas.SetTop(anchor, anchorY - 2.5);

        var visual = new DiagramVisual
        {
            Index = index,
            Region = region,
            Chip = chip,
            ChipTitle = titleBlock,
            Leader = leader,
            Anchor = anchor,
            AccentKey = accentKey,
            Locked = locked,
        };
        _diagramVisuals.Add(visual);

        // ---- 交互：热区与叫出标签联动悬停，点击即选中 ----
        void Enter()
        {
            if (_hoverBindingIndex == index)
            {
                return;
            }

            _hoverBindingIndex = index;
            RefreshDiagramVisuals();
        }

        void Leave()
        {
            if (_hoverBindingIndex != index)
            {
                return;
            }

            _hoverBindingIndex = -1;
            RefreshDiagramVisuals();
        }

        region.MouseEnter += (_, _) => Enter();
        region.MouseLeave += (_, _) => Leave();
        region.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SelectBinding(index);
        };

        chip.MouseEnter += (_, _) => Enter();
        chip.MouseLeave += (_, _) => Leave();
        chip.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SelectBinding(index);
        };

        return visual;
    }

    // ------------------------------------------------------------------ 状态着色

    private void RefreshDiagramVisuals()
    {
        foreach (var visual in _diagramVisuals)
        {
            ApplyDiagramVisual(visual);
        }

        if (_diagramLockGlyph is not null)
        {
            var selected = _selectedBindingIndex == 0;
            var hover = _hoverBindingIndex == 0;
            _diagramLockGlyph.SetResourceReference(
                TextBlock.ForegroundProperty,
                selected ? "AccentTextBrush" : hover ? "TextSecondaryBrush" : "TextTertiaryBrush");
        }
    }

    private void ApplyDiagramVisual(DiagramVisual v)
    {
        var selected = v.Index == _selectedBindingIndex;
        var hover = v.Index == _hoverBindingIndex;
        var wheelZone = v.Index is 2 or 6 or 7;

        if (v.AccentKey)
        {
            v.Region.SetResourceReference(Shape.FillProperty, selected || hover ? "DiagramRedKeyHoverBrush" : "DiagramRedKeyBrush");
            if (selected)
            {
                v.Region.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
                v.Region.StrokeThickness = 2.2;
            }
            else
            {
                v.Region.SetResourceReference(Shape.StrokeProperty, "DiagramRedKeyStrokeBrush");
                v.Region.StrokeThickness = 1;
            }
        }
        else if (v.Locked)
        {
            if (selected)
            {
                v.Region.SetResourceReference(Shape.FillProperty, "AccentSubtleBrush");
                v.Region.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
                v.Region.StrokeThickness = 2;
            }
            else
            {
                v.Region.Fill = Brushes.Transparent;
                v.Region.SetResourceReference(Shape.StrokeProperty, "DividerBrush");
                v.Region.StrokeThickness = 1.2;
            }
        }
        else if (wheelZone)
        {
            if (selected)
            {
                v.Region.SetResourceReference(Shape.FillProperty, "AccentSubtleHoverBrush");
                v.Region.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
                v.Region.StrokeThickness = 1.6;
            }
            else if (hover)
            {
                v.Region.SetResourceReference(Shape.FillProperty, "AccentSubtleBrush");
                v.Region.SetResourceReference(Shape.StrokeProperty, "ControlStrokeHoverBrush");
                v.Region.StrokeThickness = 1.2;
            }
            else
            {
                v.Region.SetResourceReference(Shape.FillProperty, "ControlBackgroundHoverBrush");
                v.Region.Stroke = Brushes.Transparent;
                v.Region.StrokeThickness = 0;
            }
        }
        else
        {
            if (selected)
            {
                v.Region.SetResourceReference(Shape.FillProperty, "AccentSubtleBrush");
                v.Region.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
                v.Region.StrokeThickness = 2;
            }
            else if (hover)
            {
                v.Region.SetResourceReference(Shape.FillProperty, "ControlBackgroundHoverBrush");
                v.Region.SetResourceReference(Shape.StrokeProperty, "ControlStrokeHoverBrush");
                v.Region.StrokeThickness = 1.4;
            }
            else
            {
                v.Region.Fill = Brushes.Transparent;
                v.Region.SetResourceReference(Shape.StrokeProperty, "ControlStrokeHoverBrush");
                v.Region.StrokeThickness = 1.2;
            }
        }

        foreach (var glyph in v.Glyphs)
        {
            glyph.SetResourceReference(Shape.StrokeProperty, selected ? "AccentTextBrush" : "TextSecondaryBrush");
        }

        v.Chip.SetResourceReference(
            Border.BackgroundProperty,
            selected ? "AccentSubtleBrush" : hover ? "ControlBackgroundHoverBrush" : "ControlBackgroundBrush");
        v.Chip.SetResourceReference(
            Border.BorderBrushProperty,
            selected ? "AccentBrush" : hover ? "ControlStrokeHoverBrush" : "ControlStrokeBrush");
        v.ChipTitle?.SetResourceReference(
            TextBlock.ForegroundProperty,
            selected ? "AccentTextBrush" : v.Locked ? "TextTertiaryBrush" : "TextSecondaryBrush");
        if (v.ChipTitle is not null)
        {
            v.ChipTitle.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }

        v.Leader.SetResourceReference(
            Shape.StrokeProperty,
            selected ? "AccentBrush" : hover ? "TextSecondaryBrush" : "TextTertiaryBrush");
        v.Leader.StrokeThickness = selected ? 1.6 : 1;
        v.Leader.Opacity = selected || hover ? 1 : 0.7;

        v.Anchor.SetResourceReference(
            Shape.FillProperty,
            selected ? "AccentBrush" : hover ? "TextSecondaryBrush" : "TextTertiaryBrush");
    }
}
