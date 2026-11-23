using System.Diagnostics;
using Avalonia;
using PlotSharp.Avalonia;

namespace PlotSharp.WaitablePresent;

// 窗口线程仅发布位置。拿到交换链槽位后，呈现线程用这一帧的视口查询原始样本并画读数线。
internal sealed class FramePointer
{
    private sealed record Input(int seq, long received, int x, int y);
    private sealed record Reading(int batch, int seq, long sampled, double? x, double? sampleX, double[] values);
    private readonly List<Input> _inputs = [];
    private readonly List<Reading> _readings = [];
    private Input? _latest;
    internal readonly Native.PointerSink Sink;
    internal bool Sweep { get; }

    internal FramePointer(bool sweep)
    {
        Sweep = sweep;
        Sink = OnMove; // 委托的生命周期覆盖 Win32 消息循环。
    }

    private void OnMove(int x, int y, int simulated)
    {
        if ((simulated != 0) != Sweep) return;
        lock (_inputs)
        {
            var input = new Input(_inputs.Count + 1, Stopwatch.GetTimestamp(), x, y);
            _inputs.Add(input);
            Volatile.Write(ref _latest, input);
        }
    }

    internal void Sample(PlotView plot, int batch)
    {
        var input = Volatile.Read(ref _latest);
        plot.UpdateSampleCursor(input == null ? null : new Point(input.x, input.y));
        var cursor = plot.SampleCursor;
        var first = cursor?.Readings[0].Sample;
        var values = cursor?.Readings.Where(r => !r.IsGap && r.Sample.HasValue).Select(r => r.Sample!.Value.Y).ToArray() ?? [];
        if (Sweep && input != null && (values.Length != 4 || cursor!.Readings.Any(r => r.Sample?.X != first?.X)))
            throw new InvalidOperationException("Incomplete four-channel cursor sample");
        _readings.Add(new(batch, input?.seq ?? 0, Stopwatch.GetTimestamp(), cursor?.X, first?.X, values));
    }

    internal void SendSweep(nint hwnd, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        while (!stop.IsCancellationRequested)
        {
            long ms = clock.ElapsedMilliseconds;
            int x = 68 + (int)(1920 * (.1 + .8 * Math.Abs(ms % 800 - 400) / 400));
            if (Native.window_sweep(hwnd, x, 26 + 540) == 0 && !stop.IsCancellationRequested)
                throw new TimeoutException("Window did not dispatch the trial input");
            while (clock.ElapsedMilliseconds < ms + 2 && !stop.IsCancellationRequested) Thread.Sleep(1);
        }
    }

    internal object Report()
    {
        lock (_inputs) return new { scenario = Sweep ? "sweep" : "mouse", inputs = _inputs.ToArray(), readings = _readings };
    }
}
