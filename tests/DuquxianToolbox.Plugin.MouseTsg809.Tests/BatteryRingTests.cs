using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DuquxianToolbox.Plugin.MouseTsg809.Views;
using WpfPath = System.Windows.Shapes.Path;

namespace DuquxianToolbox.Plugin.MouseTsg809.Tests;

/// <summary>
/// 电量圆环：纯规则（BatteryRingRules）、弧线几何（BatteryRing.BuildArcGeometry）
/// 以及控件状态（BatteryRing.Update）的单元测试。控件与几何都在独立 STA 线程上构造。
/// </summary>
public class BatteryRingTests
{
    private static void RunOnSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                failure = ExceptionDispatchInfo.Capture(error);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(40)), "STA 测试线程超时");
        failure?.Throw();
    }

    private static TextBlock FindText(BatteryRing ring) => ring.Children.OfType<TextBlock>().Single();

    private static WpfPath FindArc(BatteryRing ring) => ring.Children.OfType<WpfPath>().Single();

    // ------------------------------------------------------------------ BatteryRingRules

    [Fact]
    public void NormalizeKeepsValuesInRangeAndRejectsOutOfRange()
    {
        Assert.Null(BatteryRingRules.Normalize(null));
        Assert.Equal(0, BatteryRingRules.Normalize(0));
        Assert.Equal(100, BatteryRingRules.Normalize(100));
        Assert.Equal(85, BatteryRingRules.Normalize(85));
        Assert.Null(BatteryRingRules.Normalize(-1));
        Assert.Null(BatteryRingRules.Normalize(101));
    }

    [Fact]
    public void FormatTextRendersPercentOrDashes()
    {
        Assert.Equal("85%", BatteryRingRules.FormatText(85));
        Assert.Equal("0%", BatteryRingRules.FormatText(0));
        Assert.Equal("100%", BatteryRingRules.FormatText(100));
        Assert.Equal("--", BatteryRingRules.FormatText(null));
        Assert.Equal("--", BatteryRingRules.FormatText(101));
    }

    [Fact]
    public void IsLowTriggersAtThresholdOnlyWhenNotCharging()
    {
        Assert.True(BatteryRingRules.IsLow(20, false));
        Assert.True(BatteryRingRules.IsLow(20, null));
        Assert.False(BatteryRingRules.IsLow(20, true));
        Assert.False(BatteryRingRules.IsLow(21, false));
        Assert.False(BatteryRingRules.IsLow(null, false));
        Assert.True(BatteryRingRules.IsLow(0, false));
    }

    [Fact]
    public void FractionIsBatteryOverOneHundredOrZeroWhenUnknown()
    {
        Assert.Equal(0, BatteryRingRules.Fraction(0));
        Assert.Equal(0.5, BatteryRingRules.Fraction(50));
        Assert.Equal(1, BatteryRingRules.Fraction(100));
        Assert.Equal(0, BatteryRingRules.Fraction(null));
        Assert.Equal(0, BatteryRingRules.Fraction(101));
    }

    [Fact]
    public void ValueBrushKeyPicksTertiarySuccessOrWarning()
    {
        Assert.Equal("TextTertiaryBrush", BatteryRingRules.ValueBrushKey(null, null));
        Assert.Equal("TextTertiaryBrush", BatteryRingRules.ValueBrushKey(101, false));
        Assert.Equal("SuccessTextBrush", BatteryRingRules.ValueBrushKey(50, false));
        Assert.Equal("WarningTextBrush", BatteryRingRules.ValueBrushKey(20, false));
        Assert.Equal("WarningTextBrush", BatteryRingRules.ValueBrushKey(20, null));
        Assert.Equal("SuccessTextBrush", BatteryRingRules.ValueBrushKey(20, true));
        Assert.Equal("SuccessTextBrush", BatteryRingRules.ValueBrushKey(21, false));
    }

    // ------------------------------------------------------------------ BatteryRing.BuildArcGeometry

    [Fact]
    public void BuildArcGeometryReturnsNullForZeroNegativeAndNaN()
    {
        RunOnSta(() =>
        {
            Assert.Null(BatteryRing.BuildArcGeometry(0));
            Assert.Null(BatteryRing.BuildArcGeometry(-0.5));
            Assert.Null(BatteryRing.BuildArcGeometry(double.NaN));
        });
    }

    [Fact]
    public void BuildArcGeometryReturnsFullCircleForOneOrMore()
    {
        RunOnSta(() =>
        {
            foreach (var fraction in new[] { 1.0, 1.5 })
            {
                var geometry = BatteryRing.BuildArcGeometry(fraction);
                Assert.NotNull(geometry);
                Assert.IsType<EllipseGeometry>(geometry);
                var bounds = geometry!.Bounds;
                Assert.InRange(bounds.Width, 50, 64);
                Assert.InRange(bounds.Height, 50, 64);
                Assert.Equal(58, bounds.Width, 2);
                Assert.Equal(58, bounds.Height, 2);
                Assert.True(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= 64 && bounds.Bottom <= 64);
            }
        });
    }

    [Fact]
    public void BuildArcGeometryPartialArcsStartAtTopAndStayInsideRing()
    {
        RunOnSta(() =>
        {
            foreach (var fraction in new[] { 0.25, 0.5, 0.75 })
            {
                var geometry = BatteryRing.BuildArcGeometry(fraction);
                Assert.NotNull(geometry);
                var pathGeometry = Assert.IsType<PathGeometry>(geometry);
                var bounds = pathGeometry.Bounds;
                Assert.True(
                    bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= 64 && bounds.Bottom <= 64,
                    $"fraction {fraction} bounds {bounds} should stay inside the 64x64 ring");
                Assert.True(bounds.Width > 0 && bounds.Height > 0);

                var figure = Assert.Single(pathGeometry.Figures);
                // 圆心 32，半径 29：起点应在圆环正上方 (32, 3)。
                Assert.Equal(32, figure.StartPoint.X, 2);
                Assert.Equal(3, figure.StartPoint.Y, 2);
            }
        });
    }

    [Fact]
    public void BuildArcGeometrySweepsClockwiseFromTopToExpectedEndPoints()
    {
        RunOnSta(() =>
        {
            ArcSegment ArcFor(double fraction)
            {
                var geometry = Assert.IsType<PathGeometry>(BatteryRing.BuildArcGeometry(fraction));
                var figure = Assert.Single(geometry.Figures);
                return Assert.IsType<ArcSegment>(Assert.Single(figure.Segments));
            }

            // 圆心 (32,32)，半径 29：1/4 圈到最右侧 (61,32)，半圈到正下方 (32,61)，3/4 圈到最左侧 (3,32)。
            var quarter = ArcFor(0.25);
            Assert.Equal(61, quarter.Point.X, 2);
            Assert.Equal(32, quarter.Point.Y, 2);
            Assert.Equal(SweepDirection.Clockwise, quarter.SweepDirection);

            var half = ArcFor(0.5);
            Assert.Equal(32, half.Point.X, 2);
            Assert.Equal(61, half.Point.Y, 2);

            var threeQuarters = ArcFor(0.75);
            Assert.Equal(3, threeQuarters.Point.X, 2);
            Assert.Equal(32, threeQuarters.Point.Y, 2);
        });
    }

    [Fact]
    public void BuildArcGeometrySetsLargeArcFlagOnlyForMoreThanHalf()
    {
        RunOnSta(() =>
        {
            ArcSegment ArcFor(double fraction)
            {
                var pathGeometry = Assert.IsType<PathGeometry>(BatteryRing.BuildArcGeometry(fraction));
                return Assert.IsType<ArcSegment>(Assert.Single(Assert.Single(pathGeometry.Figures).Segments));
            }

            Assert.False(ArcFor(0.25).IsLargeArc);
            Assert.False(ArcFor(0.5).IsLargeArc);
            Assert.True(ArcFor(0.75).IsLargeArc);
        });
    }

    // ------------------------------------------------------------------ BatteryRing 控件

    [Fact]
    public void NewRingHasFixedSizeAndInitialUnknownState()
    {
        RunOnSta(() =>
        {
            var ring = new BatteryRing();
            Assert.Equal(64, ring.Width);
            Assert.Equal(64, ring.Height);
            Assert.NotNull(ring.Background);
            Assert.Equal("--", FindText(ring).Text);
            var arc = FindArc(ring);
            Assert.Equal(Visibility.Collapsed, arc.Visibility);
            Assert.Null(arc.Data);
            Assert.Equal("电量未知", Assert.IsType<string>(ring.ToolTip));
        });
    }

    [Fact]
    public void UpdateWith85ShowsTextAndVisibleArc()
    {
        RunOnSta(() =>
        {
            var ring = new BatteryRing();
            ring.Update(85, false);
            Assert.Equal("85%", FindText(ring).Text);
            var arc = FindArc(ring);
            Assert.Equal(Visibility.Visible, arc.Visibility);
            Assert.NotNull(arc.Data);
            Assert.Equal("电量 85%", Assert.IsType<string>(ring.ToolTip));
        });
    }

    [Fact]
    public void UpdateWithNullShowsDashesAndHidesArc()
    {
        RunOnSta(() =>
        {
            var ring = new BatteryRing();
            ring.Update(85, false);
            ring.Update(null, null);
            Assert.Equal("--", FindText(ring).Text);
            var arc = FindArc(ring);
            Assert.Equal(Visibility.Collapsed, arc.Visibility);
            Assert.Null(arc.Data);
            Assert.Equal("电量未知", Assert.IsType<string>(ring.ToolTip));
        });
    }

    [Fact]
    public void UpdateWith10ShowsTextAndVisibleArc()
    {
        RunOnSta(() =>
        {
            var ring = new BatteryRing();
            ring.Update(10, false);
            Assert.Equal("10%", FindText(ring).Text);
            var arc = FindArc(ring);
            Assert.Equal(Visibility.Visible, arc.Visibility);
            Assert.NotNull(arc.Data);
        });
    }

    [Fact]
    public void UpdateWith100ShowsFullCircle()
    {
        RunOnSta(() =>
        {
            var ring = new BatteryRing();
            ring.Update(100, false);
            Assert.Equal("100%", FindText(ring).Text);
            var arc = FindArc(ring);
            Assert.Equal(Visibility.Visible, arc.Visibility);
            Assert.IsType<EllipseGeometry>(arc.Data);
        });
    }

    [Fact]
    public void UpdateWith0ShowsZeroPercentWithoutArc()
    {
        RunOnSta(() =>
        {
            var ring = new BatteryRing();
            ring.Update(0, false);
            Assert.Equal("0%", FindText(ring).Text);
            var arc = FindArc(ring);
            Assert.Equal(Visibility.Collapsed, arc.Visibility);
            Assert.Null(arc.Data);
        });
    }

    [Fact]
    public void UpdateWiresThemeBrushesForNormalLowChargingAndUnknownStates()
    {
        RunOnSta(() =>
        {
            var green = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));
            var warning = new SolidColorBrush(Color.FromRgb(0xA1, 0x5C, 0x00));
            var tertiary = new SolidColorBrush(Color.FromRgb(0x8D, 0x7F, 0x6C));
            var track = new SolidColorBrush(Color.FromRgb(0xC8, 0xC0, 0xB0));

            var ring = new BatteryRing();
            ring.Resources["SuccessTextBrush"] = green;
            ring.Resources["WarningTextBrush"] = warning;
            ring.Resources["TextTertiaryBrush"] = tertiary;
            ring.Resources["ControlStrokeHoverBrush"] = track;

            var arc = FindArc(ring);
            var text = FindText(ring);
            var trackEllipse = ring.Children.OfType<System.Windows.Shapes.Ellipse>().Single();

            ring.Update(85, false);
            Assert.Same(green, arc.Stroke);
            Assert.Same(green, text.Foreground);

            ring.Update(10, false);
            Assert.Same(warning, arc.Stroke);
            Assert.Same(warning, text.Foreground);

            // 低电但正在充电：不算低电，弧线与数字回到绿色（同一控件上状态可来回切换）。
            ring.Update(10, true);
            Assert.Equal("10%", text.Text);
            Assert.Same(green, arc.Stroke);
            Assert.Same(green, text.Foreground);

            ring.Update(null, null);
            Assert.Same(tertiary, arc.Stroke);
            Assert.Same(tertiary, text.Foreground);
            Assert.Same(track, trackEllipse.Stroke);
        });
    }

    [Fact]
    public void ToolTipReflectsChargingAndUnknownState()
    {
        RunOnSta(() =>
        {
            var ring = new BatteryRing();

            ring.Update(85, false);
            Assert.Equal("电量 85%", Assert.IsType<string>(ring.ToolTip));

            ring.Update(10, true);
            Assert.Equal("电量 10%，充电中", Assert.IsType<string>(ring.ToolTip));

            ring.Update(null, null);
            Assert.Equal("电量未知", Assert.IsType<string>(ring.ToolTip));
        });
    }
}
