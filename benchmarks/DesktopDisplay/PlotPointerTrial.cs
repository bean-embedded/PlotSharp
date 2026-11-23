using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using PlotSharp.Avalonia;

namespace PlotSharp.DesktopDisplay;

internal sealed class PlotPointerTrial
{
    [DllImport("user32", SetLastError = true)]
    private static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
    private readonly nint _hwnd;
    private readonly int _left, _width, _y;
    internal readonly List<(long Time, double X)> Moves = [];
    internal readonly List<long> Readouts = [];

    internal PlotPointerTrial(Window window, PlotView plot)
    {
        _hwnd = window.TryGetPlatformHandle()!.Handle;
        var origin = plot.TranslatePoint(new Point(68, 26), window)!.Value;
        _left = (int)Math.Round(origin.X * window.RenderScaling);
        _y = (int)Math.Round(origin.Y * window.RenderScaling) + 540;
        _width = 1920;
        plot.PointerMoved += (_, e) => Moves.Add((Stopwatch.GetTimestamp(), e.GetPosition(plot).X));
        plot.PropertyChanged += (_, e) =>
        {
            if (e.Property == PlotView.SampleCursorProperty && plot.SampleCursor is { Readings.Length: 4 } cursor &&
                cursor.Readings.All(r => r.Sample.HasValue && !r.IsGap)) Readouts.Add(Stopwatch.GetTimestamp());
        };
    }

    // 仅发到验收窗口，不移动系统光标。约 500 Hz 往返扫过中间 80%，避开右端的批号探针。
    internal int Sweep(CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        int sent = 0;
        while (!stop.IsCancellationRequested)
        {
            long ms = clock.ElapsedMilliseconds;
            double position = .1 + .8 * Math.Abs(ms % 800 - 400) / 400;
            Move(_left + (int)(_width * position));
            sent++;
            while (clock.ElapsedMilliseconds < ms + 2 && !stop.IsCancellationRequested) Thread.Sleep(1);
        }
        return sent;
    }

    private void Move(int x)
    {
        if (!PostMessageW(_hwnd, 0x0200, 0, (_y << 16) | x)) throw new System.ComponentModel.Win32Exception();
    }
}
