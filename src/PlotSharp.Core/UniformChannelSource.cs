namespace PlotSharp.Core;

internal interface ILiveXySource
{
    bool IsLive => true;
    double? LatestX { get; }
    event Action? Updated;
}

/// <summary>把同步组中的一路按秒映射到通用 XY 图。原始值和覆盖窗口始终由组持有。</summary>
public sealed class UniformChannelSource : XySource, ILiveXySource
{
    internal WaveformGroup Group { get; }
    private readonly SampleStore _store;
    private readonly double _origin;
    // 只在组锁内使用。同一个适配器可供多个视图和后台读者共享。
    private readonly List<TracePoint> _points = [];

    private UniformChannelSource(WaveformGroup group, int channel, double origin)
    {
        Group = group;
        _store = group.StoreAt(channel);
        _origin = origin;
    }

    /// <summary>channel 从 0 起，xAtIndexZero 表示绝对采样序号 0 对应的秒数。冻结组仍保留原始时间坐标。</summary>
    public static UniformChannelSource FromChannel(WaveformGroup group, int channel, double xAtIndexZero = 0)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentOutOfRangeException.ThrowIfNegative(channel);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(channel, group.ChannelCount);
        if (!double.IsFinite(xAtIndexZero)) throw new ArgumentOutOfRangeException(nameof(xAtIndexZero));
        return new(group, channel, xAtIndexZero);
    }

    internal double Origin => _origin;
    internal SampleStore Store => _store;
    internal double X(long index) => _origin + index / Group.SampleRate;
    bool ILiveXySource.IsLive => Group is IWaveformUpdateSource;
    event Action? ILiveXySource.Updated
    {
        add { if (Group is IWaveformUpdateSource live) live.SamplesAppended += value; }
        remove { if (Group is IWaveformUpdateSource live) live.SamplesAppended -= value; }
    }
    double? ILiveXySource.LatestX
    {
        get { lock (Group.ReadGate) { var w = FiniteWindow(); return w.Count == 0 ? null : X(w.End - 1); } }
    }

    // 在映射后的实际 double 坐标上二分。大原点下多个序号可能映射到相同 X。
    private long Bound(long lo, long hi, double value, bool afterEqual)
    {
        while (lo < hi)
        {
            long mid = lo + (hi - lo) / 2;
            double x = X(mid);
            if (x < value || (afterEqual && x == value)) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private SampleWindow FiniteWindow()
    {
        var w = _store.Available;
        if (w.Count == 0 || double.IsFinite(X(w.End - 1))) return w;
        return new(w.Start, (int)(Bound(w.Start, w.End, double.PositiveInfinity, false) - w.Start));
    }

    internal override XyHit Lookup(double x)
    {
        lock (Group.ReadGate) return LookupLocked(x);
    }

    internal XyHit LookupLocked(double x)
    {
        var w = FiniteWindow();
        if (!double.IsFinite(x) || w.Count == 0 || x < X(w.Start) || x > X(w.End - 1)) return default;
        long right = Bound(w.Start, w.End, x, true);
        long index = right - 1;
        _store.TryRead(index, out float y);
        if (X(index) != x)
        {
            _store.TryRead(right, out float next);
            if (!float.IsFinite(y) || !float.IsFinite(next)) return XyHit.Gap;
            if (x - X(index) > X(right) - x)
            {
                index = Bound(right, w.End, X(right), true) - 1;
                _store.TryRead(index, out y);
            }
        }
        return XyHit.At(new(X(index), y));
    }

    internal override (double Left, double Right, double Bottom, double Top)? Extent
    {
        get
        {
            lock (Group.ReadGate)
            {
                _store.ProjectWindow(FiniteWindow(), 1, _points);
                if (_points.Count == 0) return null;
                double low = double.PositiveInfinity, high = double.NegativeInfinity;
                foreach (var p in _points) { low = Math.Min(low, p.Value); high = Math.Max(high, p.Value); }
                return (X(_points[0].Index), X(_points[^1].Index), low, high);
            }
        }
    }

    internal override void Project(AxisRange range, int columns, List<XySample> result)
    {
        lock (Group.ReadGate) ProjectLocked(range, columns, result);
    }

    internal void ProjectLocked(AxisRange range, int columns, List<XySample> result)
    {
        result.Clear();
        var w = FiniteWindow();
        if (w.Count == 0) return;
        long start = Math.Max(w.Start, Bound(w.Start, w.End, range.Min, false) - 1);
        long end = Bound(start, w.End, range.Max, true);
        if (end < w.End) end++;
        if (end - start <= columns)
            _store.ProjectWindow(new(start, (int)(end - start)), columns, _points);
        else
        {
            _points.Clear();
            bool newSegment = true;
            // 每列只取一次首末和极值。列末用同一个列号公式确定，保留屏外相邻点与垂直阶跃。
            while (start < end)
            {
                double col = XyWindow.Column(X(start), range, columns);
                long next = NextColumn(start, end, col, range, columns);
                _store.ProjectColumn(start, next, _points, ref newSegment);
                start = next;
            }
        }
        foreach (var p in _points) result.Add(new(X(p.Index), p.Value, p.StartsSegment));
    }

    private long NextColumn(long start, long end, double column, AxisRange range, int columns)
    {
        // 等间隔数据可以直接反算列末。仍按正向映射验证前后两点，同 X 或大原点的舍入不会改变分列。
        double boundaryX = double.Lerp(range.Min, range.Max, (column + 1) / columns);
        double guess = Math.Ceiling((boundaryX - _origin) * Group.SampleRate);
        long lo = start + 1, hi = end;
        if (double.IsFinite(guess))
        {
            long candidate = guess >= end ? end : guess <= lo ? lo : (long)guess;
            if (candidate < end && XyWindow.Column(X(candidate), range, columns) <= column) lo = candidate + 1;
            else if (XyWindow.Column(X(candidate - 1), range, columns) <= column) return candidate;
            else hi = candidate - 1;
        }
        while (lo < hi)
        {
            long mid = lo + (hi - lo) / 2;
            if (XyWindow.Column(X(mid), range, columns) <= column) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
