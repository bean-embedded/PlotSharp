using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PlotSharp.Core;

namespace PlotSharp.Avalonia;

public sealed partial class PlotView
{
    private readonly List<XySample> _envelopeLinks = [];

    private void DrawPeakEnvelope(DrawingContext context, Rect area, int columns, Pen pen, IReadOnlyList<XySample> points)
    {
        var x = ViewRange.X;
        var y = ViewRange.Y;
        double columnWidth = area.Width / columns;
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        Rect pending = default;
        _envelopeLinks.Clear();
        int lastLink = -1, previousColumn = -2;
        double previousLow = 0, previousHigh = 0;
        for (int start = 0; start < points.Count;)
        {
            var first = points[start];
            int column = Column(first.X);
            double low = first.Y, high = first.Y;
            int end = start + 1;
            // 每个连续段单独求极值。两个断开的段即使落在同一列也不能合成一个范围。
            while (end < points.Count && !points[end].BreakBefore && column >= 0 && Column(points[end].X) == column)
            {
                low = Math.Min(low, points[end].Y);
                high = Math.Max(high, points[end].Y);
                end++;
            }
            bool band = end - start > 1;
            // 只有两个端点都落在相邻带的重叠范围内，连接线才完全被覆盖。其余情况连接真实端点。
            if (!first.BreakBefore)
            {
                var previous = points[start - 1];
                bool connectorCovered = band && previousColumn == column - 1 &&
                    previous.Y >= low && previous.Y <= high && first.Y >= previousLow && first.Y <= previousHigh;
                if (!connectorCovered)
                {
                    if (lastLink != start - 1) _envelopeLinks.Add(previous with { BreakBefore = true });
                    _envelopeLinks.Add(first);
                    lastLink = start;
                }
            }
            if (band && low <= y.Max && high >= y.Min)
            {
                double left = area.X + column * columnWidth;
                double right = area.X + (column + 1) * columnWidth;
                double top = MapY(Math.Min(high, y.Max)) - pen.Thickness / 2;
                double bottom = MapY(Math.Max(low, y.Min)) + pen.Thickness / 2;
                // 包络边缘向外取整至物理像素。同高的连续列只需一次矩形填充。
                top = Math.Floor(top * scale) / scale;
                bottom = Math.Ceiling(bottom * scale) / scale;
                if (!first.BreakBefore && previousColumn == column - 1 && pending.Height > 0 &&
                    pending.Y == top && pending.Bottom == bottom)
                    pending = new Rect(pending.X, top, right - pending.X, bottom - top);
                else
                {
                    Flush();
                    pending = new Rect(left, top, right - left, bottom - top);
                }
            }
            else
            {
                Flush(); // 离开可见带就结束合并，避免后来同高的带跨过空列或屏外区间。
                if (!band && first.BreakBefore && (end == points.Count || points[end].BreakBefore))
                {
                    _envelopeLinks.Add(first); // 单个有效样本沿用折线的圆点样式。
                    lastLink = start;
                }
            }
            previousColumn = band ? column : -2;
            previousLow = low;
            previousHigh = high;
            start = end;
        }
        Flush();
        if (_envelopeLinks.Count != 0) DrawTrace(context, area, pen, _envelopeLinks);

        void Flush()
        {
            if (pending.Height > 0) context.FillRectangle(pen.Brush!, pending);
            pending = default;
        }
        int Column(double value) => InRange(value, x)
            ? Math.Min(columns - 1, (int)XyWindow.Column(value, x, columns)) : -1;
        double MapY(double value) => area.Bottom - (value - y.Min) / y.Span * area.Height;
    }
}
