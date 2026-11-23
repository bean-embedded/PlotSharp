using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using PlotSharp.Avalonia;
using PlotSharp.Core;

namespace PlotSharp.DesktopDisplay;

internal static class WindowsLifecycle
{
    [DllImport("user32")] private static extern nint WindowFromPoint(PixelPoint screen);
    [DllImport("user32")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] private static extern bool GetCursorPos(out PixelPoint point);
    [DllImport("user32")] private static extern void mouse_event(uint flags, uint x, uint y, int data, nuint extra);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    // 每次操作前确认命中测试进程。使用系统鼠标状态以覆盖真实窗口的捕获和释放。
    private static void Send(PlotView plot, double x, uint message, int button = 0)
    {
        var screen = plot.PointToScreen(new Point(x, 100));
        var target = WindowFromPoint(screen);
        GetWindowThreadProcessId(target, out var pid);
        if (pid != Environment.ProcessId) throw new InvalidOperationException("Test plot is occluded");
        if (!SetCursorPos(screen.X, screen.Y)) throw new InvalidOperationException("Cannot position pointer");
        if (message == 0x201) mouse_event(2, 0, 0, 0, 0);
        if (message == 0x202) mouse_event(4, 0, 0, 0, 0);
        if (message == 0x20a) mouse_event(0x800, 0, 0, button >> 16, 0);
    }

    internal static async Task Run(Window window, PlotView plot)
    {
        int presses = 0, releases = 0;
        var pointerPosition = new Point(-1, -1);
        plot.AddHandler(global::Avalonia.Input.InputElement.PointerPressedEvent, (_, _) => presses++, handledEventsToo: true);
        plot.AddHandler(global::Avalonia.Input.InputElement.PointerReleasedEvent, (_, _) => releases++, handledEventsToo: true);
        plot.AddHandler(global::Avalonia.Input.InputElement.PointerMovedEvent, (_, e) => pointerPosition = e.GetPosition(plot), handledEventsToo: true);
        plot.UseWindowsPresentation = true;
        plot.IsSampleCursorEnabled = true;
        plot.IsXRangeSelectionEnabled = true;
        plot.Series.Add(new(new StaticXySource([0, 5, 10], [1, 3, 2])));
        plot.SetViewRange(new(new(0, 10), new(0, 4)));
        plot.SelectedXRange = new(2, 8);
        if (!GetCursorPos(out var original)) throw new InvalidOperationException("No desktop pointer");
        try { await Exercise(); }
        finally { SetCursorPos(original.X, original.Y); }
        async Task Exercise()
        {
            for (int i = 0; i < 10; i++)
            {
                window.Content = plot;
                await Until(() => plot.IsWindowsPresentationActive);
                window.Width = 780 + 20 * (i % 3);
                await Task.Delay(100);
                double X(double value) => 68 + (plot.Bounds.Width - 90) * value / 10;
                plot.SetXRange(new(0, 10));
                plot.SelectedXRange = new(2, 8);
                Send(plot, X(2), 0x200);
                await Until(() => plot.SampleCursor != null);
                async Task Drag(double a, double b)
                {
                    int beforeDown = presses, beforeUp = releases;
                    Send(plot, X(a), 0x200);
                    await Until(() => Math.Abs(pointerPosition.X - X(a)) < 1);
                    Send(plot, X(a), 0x201, 1);
                    try
                    {
                        await Until(() => presses > beforeDown);
                        Send(plot, X(b), 0x200, 1);
                        await Until(() => Math.Abs(pointerPosition.X - X(b)) < 1);
                    }
                    finally { mouse_event(4, 0, 0, 0, 0); }
                    await Until(() => releases > beforeUp);
                }
                await Drag(2, 3); await Drag(8, 7);
                if (plot.SelectedXRange is not { } moved || Math.Abs(moved.Min - 3) > .04 || Math.Abs(moved.Max - 7) > .04)
                    throw new InvalidOperationException($"A/B drag failed: {plot.SelectedXRange}");
                await Drag(4, 5);
                if (plot.ViewRange.X.Min >= -.8) throw new InvalidOperationException("Pan failed");
                Send(plot, X(5), 0x20a, 120 << 16);
                await Until(() => plot.ViewRange.X.Span < 10);
                plot.Series[0].IsVisible = false;
                await Until(() => plot.SampleCursor == null);
                plot.Series[0].IsVisible = true;
                await Until(() => plot.SampleCursor != null);
                if (!plot.IsWindowsPresentationActive) throw new InvalidOperationException("Unexpected fallback on resize");
                window.Content = null;
                await Until(() => !plot.IsWindowsPresentationActive);
            }
        }
        Console.WriteLine($"10 attach/resize/input/detach cycles passed, scale={window.RenderScaling}");
    }

    private static async Task Until(Func<bool> ok)
    {
        var clock = Stopwatch.StartNew();
        while (!ok())
        {
            if (clock.Elapsed.TotalSeconds > 4) throw new TimeoutException("Windows plot state did not update");
            await Task.Delay(16);
        }
    }
}
