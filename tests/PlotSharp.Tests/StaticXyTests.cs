using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using PlotSharp.Avalonia;
using PlotSharp.Core;
using Xunit;

namespace PlotSharp.Tests;

public sealed class StaticXyTests
{
    [Fact]
    public void OriginalSamplesKeepDuplicateOrderGapsAndTheirOwnStorage()
    {
        XySample[] points = [new(1, 10), new(4, 20), new(4, 30), new(6, double.NaN), new(8, 40), new(11, 50, true)];
        var source = new StaticXySource(points);
        points[2] = new(4, 250);
        Assert.Equal(1..4, source.FindRange(new(4, 6)));
        Assert.Equal(new(4, 30), source[2]);
        foreach (double x in new[] { 3.5, 4 })
        {
            Assert.True(source.TryGetNearestSample(x, out var p));
            Assert.Equal(source[2], p);
        }
        Assert.True(source.TryGetNearestSample(2.5, out var tie));
        Assert.Equal(1, tie.X);
        Assert.True(source.TryGetNearestSample(6, out var gap));
        Assert.True(double.IsNaN(gap.Y));
        foreach (double x in new[] { .9, 5, 7, 9, 11.1, double.NaN })
            Assert.False(source.TryGetNearestSample(x, out _));
        Assert.Throws<ArgumentException>(() => new StaticXySource([1, 0], [1, 0]));
        Assert.Throws<ArgumentException>(() => new StaticXySource([1], []));
        Assert.Throws<ArgumentException>(() => new StaticXySource([double.NaN], [0]));
    }

    [AvaloniaFact]
    public void IrregularXControlsPixelsAndGapsDoNotConnect()
    {
        var plot = new PlotView { ShowGrid = false };
        plot.SetViewRange(new(new(0, 10), new(0, 10)));
        var line = new LineSeries(new StaticXySource([new(0, 2), new(1, 8), new(1, 3), new(2, 3),
            new(5, 3, true), new(9, 3), new(10, 6)])) { Stroke = Brushes.Lime, StrokeThickness = 2 };
        plot.Series.Add(line);
        var window = new Window { Content = plot, Width = 520, Height = 320 };
        try
        {
            window.Show();
            using var frame = window.CaptureRenderedFrame()!;
            using var pixels = frame.Lock();
            Assert.True(Ink(1, 6)); // 重复 X 的竖直阶跃
            Assert.False(Ink(3.5, 3)); // 同高的两端之间有显式缺口
            Assert.True(Ink(7, 3));
            bool Ink(double x, double y)
            {
                for (int row = 1; row < pixels.Size.Height; row++)
                for (int col = 1; col < pixels.Size.Width; col++)
                {
                    if (!plot.TryGetDataPosition(new(col, row), out var xx, out var yy) || Math.Abs(xx - x) > .04 || Math.Abs(yy - y) > .08) continue;
                    int at = row * pixels.RowBytes + col * 4;
                    if (Marshal.ReadByte(pixels.Address, at + 1) > 180 && Marshal.ReadByte(pixels.Address, at + 2) < 80) return true;
                }
                return false;
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void DenseSeriesKeepsSingleSamplePeakAndADeepZoomCrossing()
    {
        var plot = new PlotView { ShowGrid = false };
        var samples = Enumerable.Range(0, 8000).Select(i => new XySample(i, i == 4000 ? 9 : 1)).ToArray();
        plot.Series.Add(new(new StaticXySource(samples)) { Stroke = Brushes.Lime, StrokeThickness = 2 });
        var window = new Window { Content = plot, Width = 420, Height = 240 };
        try
        {
            window.Show();
            plot.SetViewRange(new(new(0, 8000), new(0, 10)));
            AssertInkNear(4000, 8, 35);
            // 这个窗口内部没有原始点，两侧相邻样本之间的连线仍然可见。
            plot.SetXRange(new(3999.25, 3999.75));
            AssertInkNear(3999.5, 5, .015);
            void AssertInkNear(double x, double y, double tolerance)
            {
                using var bitmap = window.CaptureRenderedFrame()!;
                using var pixels = bitmap.Lock();
                for (int row = 0; row < pixels.Size.Height; row++)
                for (int col = 0; col < pixels.Size.Width; col++)
                {
                    if (!plot.TryGetDataPosition(new(col, row), out double xx, out double yy) ||
                        Math.Abs(x - xx) > tolerance || Math.Abs(y - yy) > .2) continue;
                    int at = row * pixels.RowBytes + col * 4;
                    if (Marshal.ReadByte(pixels.Address, at + 1) > 160 && Marshal.ReadByte(pixels.Address, at + 2) < 80) return;
                }
                Assert.Fail("可见线段未经过预期位置");
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ViewportSupportsLinkedChartsWheelDragAndVisibleOnlyFit()
    {
        var plot = new PlotView();
        var detail = new PlotView();
        var visible = new LineSeries(new StaticXySource([10], [2]));
        plot.Series = [visible, new(new StaticXySource([1000], [-12])) { IsVisible = false }];
        int changes = 0;
        plot.ViewRangeChanged += (_, e) => { changes++; detail.SetXRange(e.Current.X); };
        detail.ViewRangeChanged += (_, e) => plot.SetXRange(e.Current.X);
        plot.FitToData();
        Assert.Equal(1, changes);
        Assert.InRange(10d, plot.ViewRange.X.Min, plot.ViewRange.X.Max);
        Assert.True(plot.ViewRange.X.Max < 1000);
        visible.IsVisible = false;
        plot.FitToData();
        Assert.Equal(1, changes);
        var window = new Window { Width = 520, Height = 320, Content = plot };
        try
        {
            window.Show();
            using var frame = window.CaptureRenderedFrame();
            var position = new Point(200, 120);
            Assert.True(plot.TryGetDataPosition(position, out var x, out var y));
            window.MouseWheel(position, new Vector(0, 1), RawInputModifiers.None);
            Assert.True(plot.TryGetDataPosition(position, out var xx, out var yy));
            Assert.Equal(x, xx, 9); Assert.Equal(y, yy, 9);
            var zoom = plot.ViewRange;
            window.MouseDown(position, MouseButton.Left);
            window.MouseMove(position + new Vector(25, 15));
            window.MouseUp(position + new Vector(25, 15), MouseButton.Left);
            Assert.True(plot.ViewRange.X.Min < zoom.X.Min);
            Assert.True(plot.ViewRange.Y.Min > zoom.Y.Min);
            Assert.Equal(detail.ViewRange.X, plot.ViewRange.X);
            Assert.False(plot.TryGetDataPosition(new(0, 0), out _, out _));
        }
        finally { window.Close(); }
    }
}
