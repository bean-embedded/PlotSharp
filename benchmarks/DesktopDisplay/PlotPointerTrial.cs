using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using PlotSharp.Avalonia;

namespace PlotSharp.DesktopDisplay;

internal sealed class PlotPointerTrial
{
    private readonly Window _window;
    private readonly PlotView _plot;
    private readonly Pointer _pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
    private readonly Point _origin;
    private readonly double _width, _height;
    internal readonly List<(long Time, double X)> Moves = [];
    internal readonly List<long> Readouts = [];
    internal readonly List<long> OtherMoves = [];
    internal readonly List<long> Exits = [];
    internal readonly List<long> OtherExits = [];

    internal PlotPointerTrial(Window window, PlotView plot)
    {
        _window = window;
        _plot = plot;
        _origin = plot.TranslatePoint(new Point(68, 26), window)!.Value;
        _width = 1920 / window.RenderScaling;
        _height = 1080 / window.RenderScaling;
        plot.PointerMoved += (_, e) =>
        {
            long stamp = Stopwatch.GetTimestamp();
            if (e.Pointer == _pointer) Moves.Add((stamp, e.GetPosition(plot).X));
            else OtherMoves.Add(stamp);
        };
        plot.PointerExited += (_, e) => (e.Pointer == _pointer ? Exits : OtherExits).Add(Stopwatch.GetTimestamp());
        plot.PropertyChanged += (_, e) =>
        {
            if (e.Property == PlotView.SampleCursorProperty && plot.SampleCursor is { Readings.Length: 4 } cursor &&
                cursor.Readings.All(r => r.Sample.HasValue && !r.IsGap)) Readouts.Add(Stopwatch.GetTimestamp());
        };
    }

    // 从控件的指针路由入口施加载荷。伪造 WM_MOUSEMOVE 会和真实鼠标的离开通知交错。
    // 每次等 UI 处理完再发下一次，UI 忙时不会积压一串已经过期的位置。
    internal int Sweep(CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        int sent = 0;
        while (!stop.IsCancellationRequested)
        {
            long ms = clock.ElapsedMilliseconds;
            double position = .1 + .8 * Math.Abs(ms % 800 - 400) / 400;
            var point = _origin + new Vector(_width * position, _height * .5);
            Dispatcher.UIThread.Invoke(() => _plot.RaiseEvent(new PointerEventArgs(
                InputElement.PointerMovedEvent, _plot, _pointer, _window, point, (ulong)ms,
                new PointerPointProperties(), KeyModifiers.None)), DispatcherPriority.Input);
            sent++;
            while (clock.ElapsedMilliseconds < ms + 2 && !stop.IsCancellationRequested) Thread.Sleep(1);
        }
        return sent;
    }
}
