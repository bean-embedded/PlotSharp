namespace PlotSharp.Core;

/// <summary>业务坐标范围。创建视口时要求端点及跨度有限，区间查询包含两端。</summary>
public readonly record struct AxisRange
{
    public AxisRange(double min, double max)
    {
        if (!IsValid(min, max)) throw new ArgumentOutOfRangeException(nameof(max), "Expected a finite increasing range.");
        Min = min;
        Max = max;
    }

    public double Min { get; }
    public double Max { get; }
    public double Span => Max - Min;
    internal static bool IsValid(double min, double max) => min < max && double.IsFinite(max - min);
}

public readonly record struct PlotViewport(AxisRange X, AxisRange Y);

/// <summary>BreakBefore 表示从当前有效点重新起笔。非有限 Y 保留原值，绘制时断线。</summary>
public readonly record struct XySample(double X, double Y, bool BreakBefore = false);

public abstract class XySource
{
    internal XySource() { }
    public abstract bool TryGetNearestSample(double x, out XySample sample);
    internal abstract (double Left, double Right, double Bottom, double Top)? Extent { get; }
    internal abstract void Project(AxisRange range, int columns, List<XySample> result);
}

/// <summary>拥有独立副本的静态有序 XY 数据。创建完成后可由多个线程或视图共享。</summary>
public sealed class StaticXySource : XySource
{
    private readonly XySample[] _samples;
    internal override (double Left, double Right, double Bottom, double Top)? Extent { get; }

    public StaticXySource(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        if (x.Length != y.Length) throw new ArgumentException("X and Y lengths must match.", nameof(y));
        _samples = new XySample[x.Length];
        for (int i = 0; i < x.Length; i++) _samples[i] = new(x[i], y[i]);
        Extent = ValidateAndMeasure();
    }

    public StaticXySource(ReadOnlySpan<XySample> samples)
    {
        _samples = samples.ToArray();
        Extent = ValidateAndMeasure();
    }

    public int Count => _samples.Length;
    public XySample this[int index] => _samples[index];

    private (double, double, double, double)? ValidateAndMeasure()
    {
        double left = double.PositiveInfinity, right = double.NegativeInfinity;
        double bottom = double.PositiveInfinity, top = double.NegativeInfinity;
        double previous = double.NegativeInfinity;
        foreach (var p in _samples)
        {
            if (!double.IsFinite(p.X) || p.X < previous)
                throw new ArgumentException("X coordinates must be finite and nondecreasing.");
            previous = p.X;
            if (!double.IsFinite(p.Y)) continue;
            left = Math.Min(left, p.X);
            right = p.X;
            bottom = Math.Min(bottom, p.Y);
            top = Math.Max(top, p.Y);
        }
        return left <= right ? (left, right, bottom, top) : null;
    }

    /// <summary>返回所有落入闭区间的原始点所占的半开索引区间，保留重复 X。</summary>
    public Range FindRange(AxisRange x)
    {
        if (x.Span <= 0) throw new ArgumentOutOfRangeException(nameof(x));
        return Bound(x.Min, afterEqual: false)..Bound(x.Max, afterEqual: true);
    }

    private int Bound(double x, bool afterEqual)
    {
        int lo = 0, hi = Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            double value = _samples[mid].X;
            if (value < x || (afterEqual && value == x)) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>按 X 取最近原始点，等距选较小 X，同 X 选末点。断段内部及范围外返回 false。</summary>
    public override bool TryGetNearestSample(double x, out XySample sample)
    {
        sample = default;
        if (!double.IsFinite(x) || Count == 0 || x < _samples[0].X || x > _samples[^1].X) return false;
        int right = Bound(x, afterEqual: true);
        var a = _samples[right - 1];
        if (a.X == x) { sample = a; return true; }
        var b = _samples[right];
        if (b.BreakBefore || !double.IsFinite(a.Y) || !double.IsFinite(b.Y)) return false;
        sample = x - a.X <= b.X - x ? a : _samples[Bound(b.X, afterEqual: true) - 1];
        return true;
    }

    internal override void Project(AxisRange range, int columns, List<XySample> result)
    {
        result.Clear();
        var visible = FindRange(range);
        // 左右各看一个相邻点，视口中间没有采样时，仍可能有一条线段穿过。
        int start = Math.Max(0, visible.Start.Value - 1);
        int end = (int)Math.Min(Count, (long)visible.End.Value + 1);
        bool dense = end - start > columns;
        bool newSegment = true;
        int i = start;
        while (i < end)
        {
            var p = _samples[i];
            if (!double.IsFinite(p.Y)) { newSegment = true; i++; continue; }
            int first = i, min = i, max = i;
            double column = Column(p.X);
            i++;
            while (dense && i < end)
            {
                var next = _samples[i];
                if (next.BreakBefore || !double.IsFinite(next.Y) || Column(next.X) != column) break;
                if (next.Y < _samples[min].Y) min = i;
                if (next.Y > _samples[max].Y) max = i;
                i++;
            }
            // 同列首、极值、末点依原始顺序输出；新段从首点起笔，即使同属一个像素列。
            result.Add(p with { BreakBefore = newSegment || p.BreakBefore });
            newSegment = false;
            int earlier = Math.Min(min, max), later = Math.Max(min, max);
            if (earlier > first && earlier < i - 1) result.Add(_samples[earlier]);
            if (later > earlier && later < i - 1) result.Add(_samples[later]);
            if (i - 1 > first) result.Add(_samples[i - 1]);
        }
        double Column(double x) => Math.Floor((x - range.Min) / range.Span * columns);
    }
}
