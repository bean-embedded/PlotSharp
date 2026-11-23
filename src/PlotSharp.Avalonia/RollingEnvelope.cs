using Avalonia;
using Avalonia.Media;
using PlotSharp.Core;

namespace PlotSharp.Avalonia;

// 对齐绝对采样序号，每个桶至多覆盖一个物理像素。拖动视口时历史桶仍可复用。
// 缺样、稀疏视口和数值精度不足时，调用方使用原来的逐段投影。
internal sealed class RollingEnvelope
{
    private record struct Band(long Start, long End, float First, float Last, float Low, float High);
    private Band[] _ring = [];
    private readonly List<TracePoint> _points = [];
    private int _stride, _count;
    private long _firstBin;
    internal bool Ready { get; private set; }

    internal bool Prepare(UniformChannelSource source, AxisRange range, int columns)
    {
        Ready = false;
        double rate = source.Group.SampleRate;
        double stride = Math.Floor(range.Span * rate / columns);
        if (stride < 16 || stride > int.MaxValue || columns > 32768) return false;
        // 放大后的业务坐标若无法区分相邻采样点，交回精确坐标二分路径。
        var w = source.Store.Available;
        if (w.Count == 0 || w.End >= (1L << 52) || source.X(w.End) - source.X(w.End - 1) < .5 / rate) return false;
        double left = (range.Min - source.Origin) * rate, right = (range.Max - source.Origin) * rate;
        if (!double.IsFinite(left) || !double.IsFinite(right) || left > w.End - 1 || right < w.Start) return false;
        long start = (long)Math.Floor(Math.Clamp(left, w.Start, w.End - 1));
        long end = 1 + (long)Math.Ceiling(Math.Clamp(right, w.Start, w.End - 1));
        if (end - start < 16) return false;
        // stride 向下取整，桶数可能略多于物理像素数。
        if (_stride != (int)stride) { _stride = (int)stride; _ring = []; }
        _firstBin = start / _stride;
        _count = checked((int)((end - 1) / _stride - _firstBin + 1));
        if (_ring.Length < _count) _ring = new Band[_count + 2];
        for (long bin = _firstBin; bin < _firstBin + _count; bin++)
        {
            ref var band = ref _ring[bin % _ring.Length];
            long a = Math.Max(start, bin * _stride), b = Math.Min(end, (bin + 1) * _stride);
            if (band.Start == a && band.End == b) continue;
            _points.Clear();
            bool segment = true;
            source.Store.ProjectColumn(a, b, _points, ref segment);
            if (_points.Count == 0 || _points[0].Index != a || _points[^1].Index != b - 1) return false;
            float low = _points[0].Value, high = low;
            for (int i = 1; i < _points.Count; i++)
            {
                if (_points[i].StartsSegment) return false;
                low = Math.Min(low, _points[i].Value); high = Math.Max(high, _points[i].Value);
            }
            band = new(a, b, _points[0].Value, _points[^1].Value, low, high);
        }
        return Ready = true;
    }

    internal void Draw(DrawingContext dc, Rect area, PlotViewport view, UniformChannelSource source, Pen pen, double scale)
    {
        double xScale = area.Width / view.X.Span, yScale = area.Height / view.Y.Span;
        double X(long index) => area.X + (source.X(index) - view.X.Min) * xScale;
        double Y(double value) => area.Bottom - (Math.Clamp(value, view.Y.Min, view.Y.Max) - view.Y.Min) * yScale;
        Rect pending = default;
        Band previous = default;
        for (int i = 0; i < _count; i++)
        {
            var band = _ring[(_firstBin + i) % _ring.Length];
            double left = X(band.Start), right = X(i == _count - 1 ? band.End - 1 : band.End);
            if (i > 0 && (previous.Last < band.Low || previous.Last > band.High || band.First < previous.Low || band.First > previous.High) &&
                Math.Max(previous.Last, band.First) >= view.Y.Min && Math.Min(previous.Last, band.First) <= view.Y.Max)
                dc.DrawLine(pen, new(X(previous.End - 1), Y(previous.Last)), new(left, Y(band.First)));
            previous = band;
            if (band.High < view.Y.Min || band.Low > view.Y.Max) { Flush(); continue; }
            double top = Math.Floor((Y(band.High) - pen.Thickness / 2) * scale) / scale;
            double bottom = Math.Ceiling((Y(band.Low) + pen.Thickness / 2) * scale) / scale;
            if (pending.Height > 0 && pending.Y == top && pending.Bottom == bottom)
                pending = new(pending.X, top, right - pending.X, bottom - top);
            else { Flush(); pending = new(left, top, Math.Max(right - left, 1 / scale), bottom - top); }
        }
        Flush();
        void Flush()
        {
            if (pending.Height > 0) dc.FillRectangle(pen.Brush!, pending);
            pending = default;
        }
    }
}
