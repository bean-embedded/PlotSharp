namespace PlotSharp.Core;

// 正序数组及环形历史共用同一套二分、缺口命中和像素列投影。调用方负责固定读取版本。
internal readonly struct XyWindow(XySample[] storage, int first, int count)
{
    public int Count => count;
    public XySample this[int i] => storage[i < storage.Length - first ? first + i : i - (storage.Length - first)];

    internal (double, double, double, double)? Measure(bool validate = false)
    {
        double left = double.PositiveInfinity, right = double.NegativeInfinity;
        double bottom = double.PositiveInfinity, top = double.NegativeInfinity;
        double previous = double.NegativeInfinity;
        for (int i = 0; i < Count; i++)
        {
            var p = this[i];
            if (validate && (!double.IsFinite(p.X) || p.X < previous))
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
            double value = this[mid].X;
            if (value < x || (afterEqual && value == x)) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>按 X 取最近原始点，等距选较小 X，同 X 选末点。断段内部及范围外返回 false。</summary>
    public bool TryGetNearestSample(double x, out XySample sample)
    {
        sample = default;
        if (!double.IsFinite(x) || Count == 0 || x < this[0].X || x > this[^1].X) return false;
        int right = Bound(x, afterEqual: true);
        var a = this[right - 1];
        if (a.X == x) { sample = a; return true; }
        var b = this[right];
        if (b.BreakBefore || !double.IsFinite(a.Y) || !double.IsFinite(b.Y)) return false;
        sample = x - a.X <= b.X - x ? a : this[Bound(b.X, afterEqual: true) - 1];
        return true;
    }

    internal static double Column(double x, AxisRange range, int columns) => Math.Floor((x - range.Min) / range.Span * columns);

    internal void Project(AxisRange range, int columns, List<XySample> result, StaticXyIndex? index = null)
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
            var p = this[i];
            if (!double.IsFinite(p.Y)) { newSegment = true; i += index?.GapLength(i, end) ?? 1; continue; }
            int first = i, min = i, max = i;
            double column = Column(p.X, range, columns);
            i++;
            while (dense && i < end)
            {
                if (index != null && i % StaticXyIndex.LeafSize == 0)
                {
                    int folded = index.Fold(i, end, range, columns, column, ref min, ref max);
                    if (folded > 0) { i += folded; continue; }
                }
                var next = this[i];
                if (next.BreakBefore || !double.IsFinite(next.Y) || Column(next.X, range, columns) != column) break;
                if (next.Y < this[min].Y) min = i;
                if (next.Y > this[max].Y) max = i;
                i++;
            }
            // 同列首、极值、末点依原始顺序输出；新段从首点起笔，即使同属一个像素列。
            result.Add(p with { BreakBefore = newSegment || p.BreakBefore });
            newSegment = false;
            int earlier = Math.Min(min, max), later = Math.Max(min, max);
            if (earlier > first && earlier < i - 1) result.Add(this[earlier]);
            if (later > earlier && later < i - 1) result.Add(this[later]);
            if (i - 1 > first) result.Add(this[i - 1]);
        }
    }
}
