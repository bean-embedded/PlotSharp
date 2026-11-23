using System.Diagnostics.Metrics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using PlotSharp.SerialMonitor;
using PlotSharp.Avalonia;
using PlotSharp.Core;
using Xunit;

namespace PlotSharp.Tests;

public sealed class SampleCursorTests
{
    [AvaloniaFact]
    public void RapidMovesOnlyRedrawTheCursorAndPublishOriginalSamplesOncePerFrame()
    {
        var plot = new PlotView { IsSampleCursorEnabled = true, ShowGrid = false };
        var duplicate = new LineSeries(new StaticXySource([0, 4, 4, 10], [1, 2, 9, 3]));
        var irregular = new LineSeries(new StaticXySource([1, 3, 7], [5, 6, 1]));
        plot.Series = [duplicate, irregular];
        plot.SetViewRange(new(new(0, 10), new(0, 10)));
        var window = new Window { Content = plot, Width = 590, Height = 300 };
        try
        {
            window.Show();
            using var initial = window.CaptureRenderedFrame()!;
            int recordings = 0, updates = 0;
            using var listener = new MeterListener();
            listener.InstrumentPublished = (inst, l) => { if (inst.Name == "plotsharp.xy.render.duration") l.EnableMeasurementEvents(inst); };
            listener.SetMeasurementEventCallback<double>((_, _, _, _) => recordings++);
            listener.Start();
            plot.PropertyChanged += (_, e) => { if (e.Property == PlotView.SampleCursorProperty) updates++; };
            // Headless 的 MouseMove 会顺便推进动画帧；直接投递一批路由事件以模拟同一帧内的抖动。
            var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            for (int x = 92; x <= 268; x++)
                plot.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, plot, pointer, window,
                    new Point(x, 91), (ulong)x, new PointerPointProperties(), KeyModifiers.None));
            Assert.Equal(0, updates);
            using var result = window.CaptureRenderedFrame()!;
            Assert.Equal(1, updates);
            Assert.Equal(0, recordings);
            var read = Assert.IsType<SampleCursorReadout>(plot.SampleCursor);
            Assert.Equal(4, read.X);
            Assert.Equal(new(4, 9), read.Readings[0].Sample);
            Assert.Equal(new(3, 6), read.Readings[1].Sample);
            Assert.True(CursorPixelsDiffer(initial, result, 268));
            irregular.IsVisible = false;
            using var changed = window.CaptureRenderedFrame();
            Assert.Single(plot.SampleCursor!.Readings);
            Assert.Equal(2, read.Readings.Length);
            // 笔的退出不应清掉仍在图上的鼠标。活动指针自己退出才清除。
            void Leave(IPointer leaving) => plot.RaiseEvent(new PointerEventArgs(InputElement.PointerExitedEvent,
                plot, leaving, window, new Point(5, 10), 300, new PointerPointProperties(), KeyModifiers.None));
            Leave(new Pointer(Pointer.GetNextFreeId(), PointerType.Pen, false));
            using var retained = window.CaptureRenderedFrame();
            Assert.NotNull(plot.SampleCursor);
            Leave(pointer);
            using var cleared = window.CaptureRenderedFrame();
            Assert.Null(plot.SampleCursor);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void StationaryCursorRefreshesOnOverwriteReplacementAndNewViewport()
    {
        var live = new StreamingXySource(3);
        live.Append([1, 2, 4], [5, 6, double.NaN]);
        var uniform = new SynchronizedWaveformBuffer(2, 8, 1);
        uniform.AppendInterleaved([1, 7, 2, 8, 3, 9, float.NaN, 10, 5, 11]);
        var first = new LineSeries(live);
        var plot = new PlotView { IsSampleCursorEnabled = true,
            Series = [first, new(UniformChannelSource.FromChannel(uniform, 0)), new(UniformChannelSource.FromChannel(uniform, 1))] };
        plot.SetXRange(new(0, 10));
        var window = new Window { Content = plot, Width = 590, Height = 300 };
        try
        {
            window.Show();
            using var initial = window.CaptureRenderedFrame();
            window.MouseMove(new(268, 90)); // x = 4
            Frame();
            Assert.True(plot.SampleCursor!.Readings[0].IsGap);
            Assert.Equal(4, plot.SampleCursor.Readings[0].Sample!.Value.X);
            Assert.Equal(new(4, 5), plot.SampleCursor.Readings[1].Sample);
            Assert.Equal(new(4, 11), plot.SampleCursor.Readings[2].Sample);
            plot.SetXRange(new(0, 5)); // 同一指针，x = 2
            Frame();
            Assert.Equal(new(2, 6), plot.SampleCursor!.Readings[0].Sample);
            live.Append([5, 6, 7], [10, 9, 8]);
            for (int i = 0; i < 6; i++) Frame();
            Assert.False(plot.SampleCursor.Readings[0].IsGap);
            Assert.Null(plot.SampleCursor.Readings[0].Sample);
            first.Source = new StaticXySource([new(0, 1), new(4, 9, true)]);
            Frame();
            Assert.True(plot.SampleCursor.Readings[0].IsGap);
            Assert.Null(plot.SampleCursor.Readings[0].Sample);
            plot.SetXRange(new(.5, 5.5)); // x = 2.5，CH1 处于缺口，CH2 等距取较早的点
            Frame();
            Assert.True(plot.SampleCursor.Readings[1].IsGap);
            Assert.Null(plot.SampleCursor.Readings[1].Sample);
            Assert.Equal(new(2, 9), plot.SampleCursor.Readings[2].Sample);
            window.MouseDown(new(268, 90), MouseButton.Left);
            Assert.Null(plot.SampleCursor);
            window.MouseUp(new(268, 90), MouseButton.Left);
            plot.IsSampleCursorEnabled = false;
            Frame();
            Assert.Null(plot.SampleCursor);
            plot.IsSampleCursorEnabled = true;
            window.MouseMove(new(280, 90));
            window.Content = null;
            Frame();
            Assert.Null(plot.SampleCursor);
            void Frame() { using var frame = window.CaptureRenderedFrame(); }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void HistoryReadoutShowsTheSingleSampleSpikeAndMissingChannel()
    {
        var window = new HistoryWindow();
        try
        {
            window.Show();
            using var frame = window.CaptureRenderedFrame();
            var detail = window.GetVisualDescendants().OfType<PlotView>().Single(p => p.Name == "Detail");
            var label = window.GetVisualDescendants().OfType<TextBlock>().Single(p => p.Name == "SampleReadout");
            detail.SetXRange(new(4.99997, 5.00003));
            var center = detail.TranslatePoint(new Point(68 + (detail.Bounds.Width - 90) / 2, 85), window)!.Value;
            window.MouseMove(center);
            using var spike = window.CaptureRenderedFrame();
            Assert.Equal(new XySample(5, 3.85f), detail.SampleCursor!.Readings[0].Sample);
            Assert.Contains($"{3.85:F3} V", label.Text);
            detail.SetXRange(new(6.6, 6.9));
            using var missing = window.CaptureRenderedFrame();
            Assert.True(detail.SampleCursor!.Readings[2].IsGap);
            Assert.Contains("缺样", label.Text);
        }
        finally { window.Close(); }
    }

    private static bool CursorPixelsDiffer(WriteableBitmap before, WriteableBitmap after, int x)
    {
        using var a = before.Lock();
        using var b = after.Lock();
        for (int y = 40; y < 180; y++)
            for (int dx = -1; dx <= 1; dx++)
                if (Marshal.ReadInt32(a.Address, y * a.RowBytes + 4 * (x + dx)) !=
                    Marshal.ReadInt32(b.Address, y * b.RowBytes + 4 * (x + dx))) return true;
        return false;
    }
}
