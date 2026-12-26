using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DuquxianToolbox.Plugin.MouseTsg809.Views;

/// <summary>
/// 电量圆环的纯计算规则（不依赖界面，便于单独测试）：
/// 数值归一化、中心文字、低电判定、弧线比例与颜色键。
/// </summary>
public static class BatteryRingRules
{
    /// <summary>低于等于该电量（且未在充电）视为低电，圆环与数字改用警告色。</summary>
    public const int LowThreshold = 20;

    /// <summary>把电量限制在 0–100；null 或超出 0–100 视为未知（读不到）。</summary>
    public static int? Normalize(int? battery)
    {
        if (battery is not int value || value < 0 || value > 100)
        {
            return null;
        }

        return value;
    }

    /// <summary>圆环中间的文字：有电量显示 “85%”，读不到时显示 “--”。</summary>
    public static string FormatText(int? battery)
        => Normalize(battery) is int value ? $"{value}%" : "--";

    /// <summary>是否处于低电状态（充电中不算低电）。</summary>
    public static bool IsLow(int? battery, bool? charging)
        => Normalize(battery) is int value && value <= LowThreshold && charging != true;

    /// <summary>绿色弧线应占整圈的比例（0–1）；未知电量时为 0。</summary>
    public static double Fraction(int? battery)
        => Normalize(battery) is int value ? value / 100.0 : 0;

    /// <summary>圆环弧线与中心数字使用的主题画刷键。</summary>
    public static string ValueBrushKey(int? battery, bool? charging)
    {
        if (Normalize(battery) is null)
        {
            return "TextTertiaryBrush";
        }

        return IsLow(battery, charging) ? "WarningTextBrush" : "SuccessTextBrush";
    }
}

/// <summary>
/// 设备卡上的电量圆环：浅灰底圈 + 从顶部顺时针绘制的电量弧线，中间是剩余电量百分比。
/// 正常为绿色，低电（≤20% 且未充电）为警告色；读不到电量时显示灰色空环与 “--”。
/// 颜色通过 DynamicResource 引用主题调色板，自动适配浅色 / 深色外观。
/// </summary>
public sealed class BatteryRing : Grid
{
    public const double Diameter = 64;
    public const double RingThickness = 6;

    private readonly Ellipse _track;
    private readonly Path _arc;
    private readonly TextBlock _percentText;

    public BatteryRing()
    {
        Width = Diameter;
        Height = Diameter;
        // 透明背景让整个圆环区域都能触发悬停提示（子元素都不接收鼠标事件）。
        Background = Brushes.Transparent;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;

        _track = new Ellipse
        {
            Width = Diameter,
            Height = Diameter,
            StrokeThickness = RingThickness,
            IsHitTestVisible = false,
            Focusable = false,
        };
        _track.SetResourceReference(Shape.StrokeProperty, "ControlStrokeHoverBrush");

        _arc = new Path
        {
            Width = Diameter,
            Height = Diameter,
            StrokeThickness = RingThickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Focusable = false,
            Visibility = Visibility.Collapsed,
        };

        _percentText = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Focusable = false,
        };

        Children.Add(_track);
        Children.Add(_arc);
        Children.Add(_percentText);

        Update(null, null);
    }

    /// <summary>按当前电量与充电状态刷新圆环与中心数字。</summary>
    public void Update(int? battery, bool? charging)
    {
        var normalized = BatteryRingRules.Normalize(battery);
        var fraction = BatteryRingRules.Fraction(battery);
        var brushKey = BatteryRingRules.ValueBrushKey(battery, charging);

        _percentText.Text = BatteryRingRules.FormatText(battery);
        _percentText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        _arc.SetResourceReference(Shape.StrokeProperty, brushKey);

        var geometry = fraction > 0 ? BuildArcGeometry(fraction) : null;
        _arc.Data = geometry;
        _arc.Visibility = geometry is null ? Visibility.Collapsed : Visibility.Visible;

        ToolTip = normalized is null
            ? "电量未知"
            : charging == true ? $"电量 {normalized}%，充电中" : $"电量 {normalized}%";
    }

    /// <summary>
    /// 生成从圆环正上方开始、顺时针扫过 fraction（0–1）圈的弧线。
    /// fraction 为 0 时返回 null（不画弧线），为 1 时返回整圆。
    /// </summary>
    public static Geometry? BuildArcGeometry(double fraction)
    {
        if (double.IsNaN(fraction) || fraction <= 0)
        {
            return null;
        }

        double center = Diameter / 2;
        double radius = (Diameter - RingThickness) / 2;

        Geometry geometry;
        if (fraction >= 1)
        {
            geometry = new EllipseGeometry(new Point(center, center), radius, radius);
        }
        else
        {
            double startAngle = -Math.PI / 2;
            double sweep = fraction * 2 * Math.PI;
            var start = new Point(center + radius * Math.Cos(startAngle), center + radius * Math.Sin(startAngle));
            double endAngle = startAngle + sweep;
            var end = new Point(center + radius * Math.Cos(endAngle), center + radius * Math.Sin(endAngle));

            var figure = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
            figure.Segments.Add(new ArcSegment(
                end,
                new Size(radius, radius),
                rotationAngle: 0,
                isLargeArc: fraction > 0.5,
                sweepDirection: SweepDirection.Clockwise,
                isStroked: true));
            geometry = new PathGeometry([figure]);
        }

        geometry.Freeze();
        return geometry;
    }
}
