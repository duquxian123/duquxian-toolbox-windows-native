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
/// 9 个叫出标签（单行显示当前动作，按键名见 ToolTip）围成一圈分布在鼠标四周，并用细引线指向鼠标上的对应位置。
/// 鼠标图形放在独立的 mouseLayer 里，内部坐标沿用原来的 336 宽坐标系，整层按 72% 缩放后平移到画布中央；
/// 示意图只用 WPF 矢量图形绘制，颜色全部取自主题调色板（或本视图内定义的红色小键笔刷）。
/// </summary>
public partial class Tsg809View
{
    private const double DiagramWidth = 530;
    private const double DiagramHeight = 368;
    private const double DiagramChipHeight = 38;

    // 鼠标层（mouseLayer）整体变换：外画布坐标 = (Offset + Scale × 内部坐标)。内部坐标即 336 宽坐标系。
    private const double DiagramMouseScale = 0.72;
    private const double DiagramMouseOffsetX = 144;
    private const double DiagramMouseOffsetY = 86.5;

    private sealed class DiagramVisual
    {
        public int Index;
        public Shape Region = null!;
        /// <summary>标签内单行显示的动作文字（原 ChipTitle 按键名标题已去掉）。</summary>
        public TextBlock ActionText = null!;
        /// <summary>锁定按键（鼠标左键）标签里排在动作文字前的小锁图标；其余标签为 null。</summary>
        public TextBlock? LockGlyph;
        /// <summary>动作文字为「宏不存在」时永远显示红色，优先级高于选中强调。</summary>
        public bool MissingMacro;
        /// <summary>该绑定处于禁用状态时动作文字用三级文字色（灰）。</summary>
        public bool Disabled;
        public Border Chip = null!;
        public Line Leader = null!;
        public Ellipse Anchor = null!;
        public bool AccentKey;
        public bool Locked;
        public BindingVisualState ChipState;
        public readonly List<Shape> Glyphs = [];
        /// <summary>左侧键选中时的外圈高亮（画在外层画布，仅选中时可见）。</summary>
        public Shape? SelectionHalo;
    }

    private readonly List<DiagramVisual> _diagramVisuals = [];
    private int _hoverBindingIndex = -1;
    private TextBlock? _diagramLockGlyph;

    // ---- 鼠标几何（俯视图，按键在上、侧键在左；内部坐标沿用原 336 宽坐标系，由 mouseLayer 整体缩放） ----
    // 紧凑机身：保留原顶部与两侧曲线，下身缩短到 y=250（原 446）并收成圆底，去掉过长的空尾巴。
    private const string MouseBodyPath =
        "M 168,16 C 120,16 91,42 89,98 C 87,128 85,158 86,184 "
        + "C 87,214 112,250 168,250 C 224,250 249,214 250,184 "
        + "C 251,158 249,128 247,98 C 245,42 216,16 168,16 Z";

    // 以下路径 / 矩形全部沿用原来的内部坐标，只是随 mouseLayer 一起缩放。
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

    // 左侧两颗侧键：可见图形是贴着机身左缘的小圆角块（内部坐标），命中热区是比它大一圈的透明矩形。
    private const double SideKeyVisualLeft = 76;
    private const double SideKeyVisualWidth = 16;
    private const double SideKeyVisualHeight = 26;
    private const double SideKeyVisualRadius = 4.5;
    private const double SideKeyVisualTop2 = 146;   // 左侧键 2（上）
    private const double SideKeyVisualTop1 = 178;   // 左侧键 1（下）
    private const double SideKeyHitLeft = 69;
    private const double SideKeyHitWidth = 30;
    private const double SideKeyHitHeight = 30;
    private const double SideKeyHitTop2 = 144;
    private const double SideKeyHitTop1 = 176;
    // 选中外圈高亮：在可见图形外再扩 3px（外画布像素），只负责显示。
    private const double SideKeyHaloPadding = 3;
    private const double SideKeyHaloRadius = 6;

    // 滚轮三个热区与两颗红色小键缩放后较小：在外层画布补一圈不可见的透明命中矩形（外画布坐标），只扩大点击范围。
    private static readonly Rect WheelHitUpRect = new(253, 107, 24, 17);
    private static readonly Rect WheelHitPressRect = new(253, 124, 24, 17);
    private static readonly Rect WheelHitDownRect = new(253, 141, 24, 18);
    private static readonly Rect RedKeyHitFirstRect = new(255, 160, 21, 15);
    private static readonly Rect RedKeyHitSecondRect = new(255, 175, 21, 15);

    // 鼠标内部坐标 → 外画布坐标（与 mouseLayer 的 Scale + Translate 变换一致）。
    private static Point MapMousePoint(double mouseX, double mouseY)
        => new(DiagramMouseOffsetX + mouseX * DiagramMouseScale, DiagramMouseOffsetY + mouseY * DiagramMouseScale);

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

        // 0) 鼠标层：内部坐标沿用原 336 宽坐标系，整层先按 72% 缩放、再平移到 (144, 86.5)，居中放在画布上。
        var mouseLayer = new Canvas
        {
            Width = 336,
            Height = 256,
            ClipToBounds = false,
            RenderTransform = new TransformGroup
            {
                Children =
                {
                    new ScaleTransform(DiagramMouseScale, DiagramMouseScale),
                    new TranslateTransform(DiagramMouseOffsetX, DiagramMouseOffsetY),
                },
            },
        };
        canvas.Children.Add(mouseLayer);

        // 1) 鼠标主体轮廓（不可点击，只作背景）
        var body = new Path { Data = Geometry.Parse(MouseBodyPath), IsHitTestVisible = false, Focusable = false };
        body.SetResourceReference(Shape.FillProperty, "ControlBackgroundBrush");
        body.SetResourceReference(Shape.StrokeProperty, "ControlStrokeBrush");
        body.StrokeThickness = 1.2;
        mouseLayer.Children.Add(body);

        // 1.5) 两条组间淡分隔线（位于标签之间的空隙里，32px 短斜线，不穿过标签、引线或鼠标；不可点击）
        //      区域 1（右键，右上）｜ 区域 2（滚轮上 / 按压 / 下，右侧竖排）｜ 区域 3（滚轮后两颗小键，下方）
        //      新左右键紧挨且整体居中后，sep1 取「右键标签中心 (307,25)」与「滚轮向上中心 (478,97)」连线的垂直平分线，中点 (392.5,61) 两侧各 16px。
        canvas.Children.Add(MakeDiagramGroupSeparator(386.29, 75.75, 398.71, 46.25));   // ① 右键 ｜ ② 滚轮三键
        canvas.Children.Add(MakeDiagramGroupSeparator(405.65, 270.94, 384.35, 247.06)); // ② 滚轮三键 ｜ ③ 滚轮后两键

        // 2) 左右主按键（上方两枚标签紧挨着，间隙 6px，整对中心 x=265 与下方两枚红键标签对齐、位于鼠标正上方）
        AddDiagramItem(canvas, mouseLayer, 0, new Path { Data = Geometry.Parse(LeftButtonPath) },
            locked: true, accentKey: false, wheelZone: false,
            chipLeft: 179, chipTop: 6, chipWidth: 78, anchorMouseX: 112, anchorMouseY: 40);
        AddDiagramItem(canvas, mouseLayer, 1, new Path { Data = Geometry.Parse(RightButtonPath) },
            locked: false, accentKey: false, wheelZone: false,
            chipLeft: 263, chipTop: 6, chipWidth: 88, anchorMouseX: 204, anchorMouseY: 28);

        // 3) 左侧两个侧键（左侧键 2 靠前/上，左侧键 1 靠后/下）：可见小图形 + 大一圈的透明命中区
        AddSideKey(canvas, mouseLayer, index: 4, visualTop: SideKeyVisualTop2, hitTop: SideKeyHitTop2,
            anchorMouseY: 159, chipTop: 164);
        AddSideKey(canvas, mouseLayer, index: 3, visualTop: SideKeyVisualTop1, hitTop: SideKeyHitTop1,
            anchorMouseY: 191, chipTop: 208);

        // 4) 滚轮：上滚 / 按压 / 下滚 三个热区（右侧竖排三枚标签；外层另加透明托底命中区）
        var wheelUp = AddDiagramItem(canvas, mouseLayer, 6, new Path { Data = Geometry.Parse(WheelUpZonePath) },
            locked: false, accentKey: false, wheelZone: true,
            chipLeft: 434, chipTop: 78, chipWidth: 88, anchorMouseX: 182, anchorMouseY: 46,
            extraHitRects: new[] { WheelHitUpRect });
        var wheelPress = AddDiagramItem(canvas, mouseLayer, 2, new Rectangle { Width = 28, Height = 24 },
            locked: false, accentKey: false, wheelZone: true,
            chipLeft: 434, chipTop: 122, chipWidth: 88, anchorMouseX: 182, anchorMouseY: 64,
            regionLeft: 154, regionTop: 52, extraHitRects: new[] { WheelHitPressRect });
        var wheelDown = AddDiagramItem(canvas, mouseLayer, 7, new Path { Data = Geometry.Parse(WheelDownZonePath) },
            locked: false, accentKey: false, wheelZone: true,
            chipLeft: 434, chipTop: 166, chipWidth: 88, anchorMouseX: 182, anchorMouseY: 88,
            extraHitRects: new[] { WheelHitDownRect });

        // 5) 滚轮后方两颗红色小键（下方横排两枚标签；外层另加透明托底命中区）
        AddDiagramItem(canvas, mouseLayer, 5, new Rectangle { Width = 20, Height = 14, RadiusX = 7, RadiusY = 7 },
            locked: false, accentKey: true, wheelZone: false,
            chipLeft: 174, chipTop: 314, chipWidth: 88, anchorMouseX: 159, anchorMouseY: 112,
            regionLeft: 158, regionTop: 106, extraHitRects: new[] { RedKeyHitFirstRect });
        AddDiagramItem(canvas, mouseLayer, 8, new Rectangle { Width = 20, Height = 14, RadiusX = 7, RadiusY = 7 },
            locked: false, accentKey: true, wheelZone: false,
            chipLeft: 268, chipTop: 314, chipWidth: 88, anchorMouseX: 176, anchorMouseY: 133,
            regionLeft: 158, regionTop: 126, extraHitRects: new[] { RedKeyHitSecondRect });

        // 6) 鼠标左键的锁图标（画在按键内部、mouseLayer 内，随鼠标一起缩放）
        _diagramLockGlyph = TsgUi.Icon("\uE72E", 17, "TextTertiaryBrush");
        _diagramLockGlyph.IsHitTestVisible = false;
        Canvas.SetLeft(_diagramLockGlyph, 109);
        Canvas.SetTop(_diagramLockGlyph, 63);
        mouseLayer.Children.Add(_diagramLockGlyph);

        // 7) 滚轮轮廓与提示图形（▲ / 按压圆环 / ▼），都在 mouseLayer 内，内部坐标不变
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
        mouseLayer.Children.Add(wheelOutline);

        var upGlyph = MakeChevron(new(162, 44), new(168, 37.5), new(174, 44));
        var pressRing = new Ellipse { Width = 10, Height = 10, StrokeThickness = 1.7, IsHitTestVisible = false };
        Canvas.SetLeft(pressRing, 163);
        Canvas.SetTop(pressRing, 59);
        var pressDot = new Ellipse { Width = 3.6, Height = 3.6, IsHitTestVisible = false };
        pressDot.SetResourceReference(Shape.FillProperty, "TextSecondaryBrush");
        Canvas.SetLeft(pressDot, 166.2);
        Canvas.SetTop(pressDot, 62.2);
        var downGlyph = MakeChevron(new(162, 84), new(168, 90.5), new(174, 84));
        mouseLayer.Children.Add(upGlyph);
        mouseLayer.Children.Add(pressRing);
        mouseLayer.Children.Add(pressDot);
        mouseLayer.Children.Add(downGlyph);
        wheelUp.Glyphs.Add(upGlyph);
        wheelPress.Glyphs.Add(pressRing);
        wheelDown.Glyphs.Add(downGlyph);

        // 8) 引线、锚点与叫出标签：在 AddDiagramItem 里直接画在外层画布最上层（跨过鼠标图形时仍清晰）。
        BindingDiagramHost.Child = canvas;
        RefreshDiagramVisuals();
    }

    // 左侧键：可见小图形交给 AddDiagramItem 着色，透明命中矩形负责点击/悬停，外层画布再加一圈仅选中可见的外圈高亮。
    private void AddSideKey(Canvas canvas, Canvas mouseLayer, int index, double visualTop, double hitTop, double anchorMouseY, double chipTop)
    {
        var visual = new Rectangle
        {
            Width = SideKeyVisualWidth,
            Height = SideKeyVisualHeight,
            RadiusX = SideKeyVisualRadius,
            RadiusY = SideKeyVisualRadius,
            IsHitTestVisible = false,
            Focusable = false,
        };
        var hit = new Rectangle
        {
            Width = SideKeyHitWidth,
            Height = SideKeyHitHeight,
            Fill = Brushes.Transparent,
            Stroke = null,
        };
        AddDiagramItem(canvas, mouseLayer, index, visual,
            locked: false, accentKey: false, wheelZone: false,
            chipLeft: 6, chipTop: chipTop, chipWidth: 78,
            anchorMouseX: 84, anchorMouseY: anchorMouseY,
            regionLeft: SideKeyVisualLeft, regionTop: visualTop,
            hitRegion: hit, hitLeft: SideKeyHitLeft, hitTop: hitTop,
            selectionHalo: MakeSideKeySelectionHalo(visualTop));
    }

    // 左侧键选中时的外圈高亮（外层画布坐标）：比可见小图形向外扩 SideKeyHaloPadding，默认隐藏。
    private static Rectangle MakeSideKeySelectionHalo(double visualTopMouse)
    {
        var keyLeft = DiagramMouseOffsetX + SideKeyVisualLeft * DiagramMouseScale;
        var keyTop = DiagramMouseOffsetY + visualTopMouse * DiagramMouseScale;
        var keyWidth = SideKeyVisualWidth * DiagramMouseScale;
        var keyHeight = SideKeyVisualHeight * DiagramMouseScale;
        var halo = new Rectangle
        {
            Width = keyWidth + SideKeyHaloPadding * 2,
            Height = keyHeight + SideKeyHaloPadding * 2,
            RadiusX = SideKeyHaloRadius,
            RadiusY = SideKeyHaloRadius,
            Fill = Brushes.Transparent,
            StrokeThickness = 1.2,
            IsHitTestVisible = false,
            Focusable = false,
            Visibility = Visibility.Collapsed,
        };
        halo.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
        Canvas.SetLeft(halo, keyLeft - SideKeyHaloPadding);
        Canvas.SetTop(halo, keyTop - SideKeyHaloPadding);
        return halo;
    }

    // 标签分组之间的极淡短斜线（位于两组标签之间的空隙）：颜色随主题动态切换。
    private static Line MakeDiagramGroupSeparator(double x1, double y1, double x2, double y2)
    {
        var separator = new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            StrokeThickness = 1,
            IsHitTestVisible = false,
            Focusable = false,
            SnapsToDevicePixels = true,
        };
        separator.SetResourceReference(Shape.StrokeProperty, "DiagramGroupSeparatorBrush");
        return separator;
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

    // 引线起点：从标签矩形中心向锚点作射线，与标签矩形边界的交点
    // （上方标签从下边出、下方标签从上边出、左侧标签从右边出、右侧标签从左边出）。
    private static Point DiagramLeaderStart(double chipLeft, double chipTop, double chipWidth, double chipHeight, Point anchor)
    {
        var centerX = chipLeft + chipWidth / 2;
        var centerY = chipTop + chipHeight / 2;
        var dx = anchor.X - centerX;
        var dy = anchor.Y - centerY;
        var tX = dx != 0 ? chipWidth / 2 / Math.Abs(dx) : double.PositiveInfinity;
        var tY = dy != 0 ? chipHeight / 2 / Math.Abs(dy) : double.PositiveInfinity;
        var t = Math.Min(tX, tY);
        return new Point(centerX + dx * t, centerY + dy * t);
    }

    // 交互统一挂在“命中目标”上：热区图形本身，或左侧键 / 滚轮 / 红键的透明命中矩形。
    private void AttachDiagramInteraction(FrameworkElement target, int index, bool locked, string tooltip)
    {
        target.Focusable = false;
        target.Cursor = locked ? Cursors.Arrow : Cursors.Hand;
        target.ToolTip = tooltip;
        target.MouseEnter += (_, _) => EnterDiagramItem(index);
        target.MouseLeave += (_, _) => LeaveDiagramItem(index);
        target.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            SelectBinding(index);
        };
    }

    private void EnterDiagramItem(int index)
    {
        if (_hoverBindingIndex == index)
        {
            return;
        }

        _hoverBindingIndex = index;
        RefreshDiagramVisuals();
    }

    private void LeaveDiagramItem(int index)
    {
        if (_hoverBindingIndex != index)
        {
            return;
        }

        _hoverBindingIndex = -1;
        RefreshDiagramVisuals();
    }

    private DiagramVisual AddDiagramItem(
        Canvas canvas,
        Canvas mouseLayer,
        int index,
        Shape region,
        bool locked,
        bool accentKey,
        bool wheelZone,
        double chipLeft,
        double chipTop,
        double chipWidth,
        double anchorMouseX,
        double anchorMouseY,
        double regionLeft = 0,
        double regionTop = 0,
        Shape? hitRegion = null,
        double hitLeft = 0,
        double hitTop = 0,
        Shape? selectionHalo = null,
        IReadOnlyList<Rect>? extraHitRects = null)
    {
        var profile = Profile!;
        var binding = FindBinding(index);
        var name = SlotTitle(index);
        var label = binding is null
            ? new CurrentLabelResult("未配置", false, false)
            : TsgMacroUtils.CurrentLabel(binding, profile.Macros);
        var actionText = label.MissingMacro ? "宏不存在" : label.Label;
        var disabledBinding = binding is not null && TsgMacroUtils.IsDisabledBinding(binding);
        // 初始色（RefreshDiagramVisuals 会按「缺宏红 > 选中强调 > 禁用灰 > 普通」重新着色）。
        var actionBrushKey = label.MissingMacro ? "ErrorTextBrush" : "TextPrimaryBrush";
        var tooltip = locked ? $"{name}：{actionText}（已锁定）" : $"{name}：{actionText}";
        // 叫出标签的状态色：鼠标左键（锁定）与找不到绑定保持中性，其余与右侧下拉框一致（绿 / 橙 / 红）。
        var chipState = locked ? BindingVisualState.Neutral : BindingVisualStateOf(binding, label);
        var anchor = MapMousePoint(anchorMouseX, anchorMouseY);

        // ---- 按键图形（画进 mouseLayer，内部坐标；缩放后显示更小的侧键、滚轮与红键） ----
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
        mouseLayer.Children.Add(region);

        // 左侧键：可见图形只负责显示着色，交互挂在透明命中矩形上（比可见图形大一圈，好点中）。
        if (hitRegion is not null)
        {
            region.IsHitTestVisible = false;
            AttachDiagramInteraction(hitRegion, index, locked, tooltip);
            Canvas.SetLeft(hitRegion, hitLeft);
            Canvas.SetTop(hitRegion, hitTop);
            mouseLayer.Children.Add(hitRegion);
        }
        else
        {
            AttachDiagramInteraction(region, index, locked, tooltip);
        }

        // 外层画布的透明托底命中区（滚轮三热区、两颗红色小键）：只扩大点击范围，不参与绘制，放在标签与引线之下。
        if (extraHitRects is not null)
        {
            foreach (var rect in extraHitRects)
            {
                var helper = new Rectangle
                {
                    Width = rect.Width,
                    Height = rect.Height,
                    Fill = Brushes.Transparent,
                    Stroke = null,
                };
                AttachDiagramInteraction(helper, index, locked, tooltip);
                Canvas.SetLeft(helper, rect.X);
                Canvas.SetTop(helper, rect.Y);
                canvas.Children.Add(helper);
            }
        }

        // 左侧键选中时的外圈高亮（只显示，不参与命中测试；由 ApplyDiagramVisual 切换显示/隐藏）。
        if (selectionHalo is not null)
        {
            canvas.Children.Add(selectionHalo);
        }

        // ---- 叫出标签（去掉按键名标题，只留单行动作文字，13px 半粗居中；按键名在 ToolTip 里看） ----
        const double actionFontSize = 13;
        TextBlock actionBlock;
        FrameworkElement chipContent;
        TextBlock? lockGlyph = null;
        if (locked)
        {
            // 鼠标左键：保留小锁图标，与动作文字同一行排在最前。
            // 用 Grid（图标列 Auto + 文字列 *）而不是横向 StackPanel，给文字列有限宽度，省略号截断才生效。
            var row = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            lockGlyph = TsgUi.Icon("\uE72E", 10, "TextTertiaryBrush");
            lockGlyph.VerticalAlignment = VerticalAlignment.Center;
            lockGlyph.Margin = new Thickness(0, 0, 3, 0);
            Grid.SetColumn(lockGlyph, 0);
            row.Children.Add(lockGlyph);

            actionBlock = TsgUi.Text(actionText, actionFontSize, actionBrushKey, FontWeights.SemiBold, trim: true);
            actionBlock.VerticalAlignment = VerticalAlignment.Center;
            actionBlock.TextAlignment = TextAlignment.Center;
            Grid.SetColumn(actionBlock, 1);
            row.Children.Add(actionBlock);
            chipContent = row;
        }
        else
        {
            actionBlock = TsgUi.Text(actionText, actionFontSize, actionBrushKey, FontWeights.SemiBold, trim: true);
            actionBlock.HorizontalAlignment = HorizontalAlignment.Stretch;
            actionBlock.VerticalAlignment = VerticalAlignment.Center;
            actionBlock.TextAlignment = TextAlignment.Center;
            chipContent = actionBlock;
        }

        var chip = new Border
        {
            Width = chipWidth,
            Height = DiagramChipHeight,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(4, 2, 4, 2),
            BorderThickness = new Thickness(1),
            Child = chipContent,
            SnapsToDevicePixels = true,
        };
        chip.SetResourceReference(Border.BackgroundProperty, "ControlBackgroundBrush");
        chip.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeBrush");
        AttachDiagramInteraction(chip, index, locked, tooltip);
        Canvas.SetLeft(chip, chipLeft);
        Canvas.SetTop(chip, chipTop);

        // ---- 引线与锚点（外层画布坐标）：起点是标签边缘朝向锚点的那一点 ----
        var leaderStart = DiagramLeaderStart(chipLeft, chipTop, chipWidth, DiagramChipHeight, anchor);
        var leader = new Line
        {
            X1 = leaderStart.X,
            Y1 = leaderStart.Y,
            X2 = anchor.X,
            Y2 = anchor.Y,
            IsHitTestVisible = false,
            SnapsToDevicePixels = true,
        };
        leader.SetResourceReference(Shape.StrokeProperty, "TextTertiaryBrush");
        leader.StrokeThickness = 1;
        leader.Opacity = 0.7;

        var anchorDot = new Ellipse { Width = 5, Height = 5, IsHitTestVisible = false, SnapsToDevicePixels = true };
        anchorDot.SetResourceReference(Shape.FillProperty, "TextTertiaryBrush");
        Canvas.SetLeft(anchorDot, anchor.X - 2.5);
        Canvas.SetTop(anchorDot, anchor.Y - 2.5);

        canvas.Children.Add(leader);
        canvas.Children.Add(anchorDot);
        canvas.Children.Add(chip);

        var visual = new DiagramVisual
        {
            Index = index,
            Region = region,
            Chip = chip,
            ActionText = actionBlock,
            LockGlyph = lockGlyph,
            MissingMacro = label.MissingMacro,
            Disabled = disabledBinding,
            Leader = leader,
            Anchor = anchorDot,
            AccentKey = accentKey,
            Locked = locked,
            ChipState = chipState,
            SelectionHalo = selectionHalo,
        };
        _diagramVisuals.Add(visual);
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

        // 左侧键选中时，另外点亮外层画布上的外圈高亮（可见图形只有 11.5×18.7，加一圈更醒目）。
        if (v.SelectionHalo is not null)
        {
            v.SelectionHalo.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }

        foreach (var glyph in v.Glyphs)
        {
            glyph.SetResourceReference(Shape.StrokeProperty, selected ? "AccentTextBrush" : "TextSecondaryBrush");
        }

        if (v.ChipState == BindingVisualState.Neutral)
        {
            v.Chip.SetResourceReference(
                Border.BackgroundProperty,
                selected ? "AccentSubtleBrush" : hover ? "ControlBackgroundHoverBrush" : "ControlBackgroundBrush");
            v.Chip.SetResourceReference(
                Border.BorderBrushProperty,
                selected ? "AccentBrush" : hover ? "ControlStrokeHoverBrush" : "ControlStrokeBrush");
            v.Chip.BorderThickness = new Thickness(1);
        }
        else
        {
            // 状态色始终保留（绿 = 与鼠标一致，橙 = 已修改，红 = 宏不存在）；选中 / 悬停只加粗描边，不覆盖状态色。
            var (borderKey, backgroundKey) = v.ChipState switch
            {
                BindingVisualState.Synced => ("BindingSyncedBrush", "BindingSyncedBackgroundBrush"),
                BindingVisualState.Pending => ("BindingPendingBrush", "BindingPendingBackgroundBrush"),
                _ => ("ErrorTextBrush", "ControlBackgroundBrush"),
            };
            v.Chip.SetResourceReference(Border.BackgroundProperty, backgroundKey);
            v.Chip.SetResourceReference(Border.BorderBrushProperty, borderKey);
            v.Chip.BorderThickness = new Thickness(selected ? 2 : hover ? 1.6 : 1.2);
        }
        // 动作文字配色优先级：宏不存在（红） > 选中（强调色） > 绑定已禁用（三级灰） > 普通主文字色。
        var actionForegroundKey = v.MissingMacro
            ? "ErrorTextBrush"
            : selected
                ? "AccentTextBrush"
                : v.Disabled ? "TextTertiaryBrush" : "TextPrimaryBrush";
        v.ActionText.SetResourceReference(TextBlock.ForegroundProperty, actionForegroundKey);
        v.ActionText.FontWeight = FontWeights.SemiBold;
        if (v.LockGlyph is not null)
        {
            v.LockGlyph.SetResourceReference(
                TextBlock.ForegroundProperty,
                selected ? "AccentTextBrush" : "TextTertiaryBrush");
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
