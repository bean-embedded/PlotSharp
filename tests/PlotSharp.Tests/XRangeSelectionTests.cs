using System.Diagnostics.Metrics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using PlotSharp.Avalonia;
using PlotSharp.Core;
using PlotSharp.SerialMonitor;
using Avalonia.VisualTree;
using Xunit;

namespace PlotSharp.Tests;

public sealed class XRangeSelectionTests
{
    [AvaloniaFact]
    public void DragEachEdgeKeepsOppositeCoordinateInHeadlessFallback()
    {
        var plot = new PlotView { UseWindowsPresentation = true, IsXRangeSelectionEnabled = true, SelectedXRange = new(2, 8) };
        plot.SetXRange(new(0, 10));
        var window = new Window { Content = plot, Width = 590, Height = 300 };
        try
        {
            window.Show();
            using var rendered = window.CaptureRenderedFrame();
            Assert.False(plot.IsWindowsPresentationActive);
            void Drag(int x, int end)
            {
                window.MouseDown(new(x, 100), MouseButton.Left);
                window.MouseMove(new(end, 100), RawInputModifiers.LeftMouseButton);
                window.MouseUp(new(end, 100), MouseButton.Left);
            }
            Drag(168, 218);
            Assert.Equal(new(3, 8), plot.SelectedXRange);
            Drag(468, 418);
            Assert.Equal(new(3, 7), plot.SelectedXRange);
            Assert.Equal(new(0, 10), plot.ViewRange.X);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ReverseDragClampsAndCommitsOnceWhilePreviewOnlyChangesOverlay()
    {
        var plot = new PlotView { IsXRangeSelectionEnabled = true, ShowGrid = false };
        var detail = new PlotView();
        var old = new AxisRange(1, 2);
        plot.SetXRange(new(0, 10));
        plot.SelectedXRange = old;
        int commits = 0;
        plot.XRangeSelected += (_, e) => { commits++; detail.SetXRange(e.Range); };
        var window = new Window { Content = plot, Width = 590, Height = 300 };
        try
        {
            window.Show();
            using var initial = window.CaptureRenderedFrame()!;
            window.MouseDown(new(468, 100), MouseButton.Left, RawInputModifiers.Shift);
            window.MouseMove(new(45, 100), RawInputModifiers.LeftMouseButton);
            using var preview = window.CaptureRenderedFrame()!;
            Assert.NotEqual(Pixel(initial, 320, 70), Pixel(preview, 320, 70));
            Assert.Equal(old, plot.SelectedXRange);
            Assert.Equal(0, commits);
            window.MouseUp(new(45, 100), MouseButton.Left);
            Assert.Equal(1, commits);
            Assert.Equal(new(0, 8), plot.SelectedXRange);
            Assert.Equal(new(0, 8), detail.ViewRange.X);
            Assert.Equal(new(0, 10), plot.ViewRange.X);
            plot.SelectedXRange = null;
            using var cleared = window.CaptureRenderedFrame()!;
            Assert.Equal(Pixel(initial, 320, 70), Pixel(cleared, 320, 70));
            Assert.Equal(1, commits);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void EscapeDisableTinyDragAndCaptureLossPreserveLastSelection()
    {
        var initial = new AxisRange(.2, .4);
        var plot = new PlotView { IsXRangeSelectionEnabled = true, SelectedXRange = initial };
        var window = new Window { Content = plot, Width = 590, Height = 300 };
        int commits = 0;
        plot.XRangeSelected += (_, _) => commits++;
        try
        {
            window.Show();
            using var frame = window.CaptureRenderedFrame();
            void Down() => window.MouseDown(new(170, 100), MouseButton.Left, RawInputModifiers.Shift);
            void Move() => window.MouseMove(new(330, 100), RawInputModifiers.LeftMouseButton);
            void Up() => window.MouseUp(new(330, 100), MouseButton.Left);
            Down(); Move(); window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None); Up();
            Assert.Equal(0, commits);
            Down(); Move(); plot.IsXRangeSelectionEnabled = false; Up();
            plot.IsXRangeSelectionEnabled = true;
            Down(); window.MouseUp(new(171, 150), MouseButton.Left);
            Down(); Move(); window.Content = null; window.Content = plot; Up();
            Assert.Equal(0, commits);
            Assert.Equal(initial, plot.SelectedXRange);
            window.MouseDown(new(150, 120), MouseButton.Left);
            window.MouseMove(new(200, 120), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new(200, 120), MouseButton.Left);
            Assert.True(plot.ViewRange.X.Min < 0);
            Assert.Equal(0, commits);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void HistoryDemoLinksViewsAndDraggingOnlyRendersTheSelectionBand()
    {
        var window = new HistoryWindow();
        try
        {
            window.Show();
            using var frame = window.CaptureRenderedFrame();
            var plots = window.GetVisualDescendants().OfType<PlotView>().ToArray();
            var overview = plots.Single(p => p.Name == "Overview");
            var detail = plots.Single(p => p.Name == "Detail");
            Assert.Same(overview.Series[0].Source, detail.Series[0].Source);
            Assert.True(detail.Series[0].Source!.TryGetNearestSample(5, out var spike));
            Assert.Equal(3.85f, (float)spike.Y);
            Assert.True(detail.Series[2].Source!.TryGetNearestSample(6.75, out var gap));
            Assert.True(double.IsNaN(gap.Y));

            // 挂载和聚焦产生的首帧先处理完，只测随后几次移动是否触发曲线重画。
            Point At(double x) => overview.TranslatePoint(new Point(x, 60), window)!.Value;
            window.MouseDown(At(135), MouseButton.Left, RawInputModifiers.Shift);
            using var pressed = window.CaptureRenderedFrame();
            int records = 0;
            using var listener = new MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Name == "plotsharp.xy.render.duration") l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<double>((_, _, _, _) => records++);
            listener.Start();
            var before = detail.ViewRange;
            for (int x = 200; x <= 350; x += 50)
            {
                window.MouseMove(At(x), RawInputModifiers.LeftMouseButton);
                using var preview = window.CaptureRenderedFrame();
            }
            Assert.Equal(0, records);
            Assert.Equal(before, detail.ViewRange);
            window.MouseUp(At(350), MouseButton.Left);
            using var after = window.CaptureRenderedFrame();
            Assert.True(records > 0);
            Assert.NotEqual(before.X, detail.ViewRange.X);
            Assert.Equal(detail.ViewRange.X, overview.SelectedXRange);
            Assert.Equal(before.Y, detail.ViewRange.Y);
            detail.SetXRange(new(4.99997, 5.00003));
            Assert.Equal(detail.ViewRange.X, overview.SelectedXRange);
        }
        finally { window.Close(); }
    }

    private static int Pixel(WriteableBitmap frame, int x, int y)
    {
        using var pixels = frame.Lock();
        return System.Runtime.InteropServices.Marshal.ReadInt32(pixels.Address, y * pixels.RowBytes + x * 4);
    }
}
