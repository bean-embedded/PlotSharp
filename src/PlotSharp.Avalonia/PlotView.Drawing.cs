using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using PlotSharp.Core;

namespace PlotSharp.Avalonia;

public sealed partial class PlotView
{
    private static readonly Meter Meter = new("PlotSharp.Avalonia.Xy");
    private static readonly Histogram<double> RecordTime = Meter.CreateHistogram<double>("plotsharp.xy.render.duration", "ms");
    private readonly List<XySample> _trace = [];
    private static readonly IBrush[] DarkPalette = [Brushes.Turquoise, Brushes.Gold, Brushes.Plum, Brushes.LightSkyBlue];
    private static readonly IBrush[] LightPalette = [Brushes.Teal, Brushes.DarkOrange, Brushes.DarkMagenta, Brushes.RoyalBlue];

    // 桌面验收宿主可替换曲线层。坐标轴、实时调度与指针读数仍经过完整控件。
    internal Action<DrawingContext, Rect>? TrialSeriesLayer { get; set; }

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_surface == null) BeginStreamRender();
        DrawPlot(context);
    }

    private void DrawPlot(DrawingContext context)
    {
        long begin = RecordTime.Enabled ? Stopwatch.GetTimestamp() : 0;
        bool dark = ActualThemeVariant == ThemeVariant.Dark;
        var text = dark ? Brushes.LightGray : Brushes.DimGray;
        var grid = new Pen(dark ? Brushes.DarkSlateGray : Brushes.Gainsboro, 1);
        context.FillRectangle(dark ? Brushes.Black : Brushes.White, new Rect(Bounds.Size));
        Rect area = Area;
        if (area.Width < 20 || area.Height < 20) return;
        DrawAxes(context, area, text, grid);
        using var clip = context.PushClip(area);
        if (TrialSeriesLayer is { } layer) layer(context, area);
        else DrawSeries(context, area, dark);
        if (begin != 0) RecordTime.Record(Stopwatch.GetElapsedTime(begin).TotalMilliseconds);
    }

    private void DrawSeries(DrawingContext context, Rect area, bool dark)
    {
        var palette = dark ? DarkPalette : LightPalette;
        int columns = Math.Max(1, (int)Math.Ceiling(area.Width * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1)));
        bool rolling = _surface != null;
        if (rolling)
        {
            foreach (var line in Series)
                if (line.IsVisible && line.Source is UniformChannelSource source && line.UsePeakEnvelope &&
                    (line.Stroke ?? palette[0]) is ISolidColorBrush { Color.A: 255, Opacity: 1 } && !_rolling.ContainsKey(source))
                    _rolling.Add(source, new());
            // 同一源也可以同时以折线或不同透明度显示，此时保留逐段投影。
            foreach (var line in Series)
                if (line.IsVisible && line.Source is UniformChannelSource source &&
                    (!line.UsePeakEnvelope || (line.Stroke ?? palette[0]) is not ISolidColorBrush { Color.A: 255, Opacity: 1 })) _rolling.Remove(source);
        }
        ProjectUniformGroups(ViewRange.X, columns, rolling);
        for (int i = 0; i < Series.Count; i++)
        {
            var line = Series[i];
            if (!line.IsVisible || line.Source == null) continue;
            var pen = new Pen(line.Stroke ?? palette[i % palette.Length], line.StrokeThickness);
            if (rolling && line.Source is UniformChannelSource dense && _rolling.TryGetValue(dense, out var cache) && cache.Ready)
            {
                cache.Draw(context, area, ViewRange, dense, pen, TopLevel.GetTopLevel(this)!.RenderScaling);
                continue;
            }
            IReadOnlyList<XySample> points;
            if (line.Source is UniformChannelSource uniform) points = UniformTrace(uniform);
            else
            {
                line.Source.Project(ViewRange.X, columns, _trace);
                points = _trace;
            }
            if (line.UsePeakEnvelope && points.Count > columns && pen.Brush is ISolidColorBrush { Color.A: 255, Opacity: 1 })
                DrawPeakEnvelope(context, area, columns, pen, points);
            else
                DrawTrace(context, area, pen, points);
        }
    }

    private void DrawAxes(DrawingContext context, Rect area, IBrush ink, Pen grid)
    {
        int nx = Math.Clamp((int)(area.Width / 105), 1, 8), ny = Math.Clamp((int)(area.Height / 55), 1, 6);
        foreach (double value in Ticks(ViewRange.X, nx))
        {
            double x = area.X + (value - ViewRange.X.Min) / ViewRange.X.Span * area.Width;
            if (ShowGrid) context.DrawLine(grid, new(x, area.Y), new(x, area.Bottom));
            var label = Text(FormatTick(ViewRange.X, value));
            context.DrawText(label, new(Math.Clamp(x - label.Width / 2, 0, Math.Max(0, Bounds.Width - label.Width)), area.Bottom + 4));
        }
        foreach (double value in Ticks(ViewRange.Y, ny))
        {
            double y = area.Bottom - (value - ViewRange.Y.Min) / ViewRange.Y.Span * area.Height;
            if (ShowGrid) context.DrawLine(grid, new(area.X, y), new(area.Right, y));
            var label = Text(FormatTick(ViewRange.Y, value));
            context.DrawText(label, new(Math.Max(0, area.X - label.Width - 6), y - label.Height / 2));
        }
        context.DrawRectangle(null, grid, area);
        context.DrawText(Text(YAxis.Title), new(area.X, 3));
        var title = Text(XAxis.Title);
        context.DrawText(title, new(area.Center.X - title.Width / 2, area.Bottom + 25));
        FormattedText Text(string value) => new(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 12, ink);
    }

    private static IEnumerable<double> Ticks(AxisRange range, int count)
    {
        // 滚动时刻度固定在 1、2、5 的十进制倍数，便于读出跨帧时间差。
        double ideal = range.Span / count;
        double unit = Math.Pow(10, Math.Floor(Math.Log10(ideal)));
        double ratio = ideal / unit;
        double step = unit * (ratio <= 1 ? 1 : ratio <= 2 ? 2 : ratio <= 5 ? 5 : 10);
        double tick = Math.Ceiling(range.Min / step) * step;
        if (!double.IsFinite(tick) || tick + step == tick || tick > range.Max)
        {
            yield return range.Min;
            yield return range.Max;
            yield break;
        }
        for (int i = 0; i <= count + 1 && tick <= range.Max; i++)
        {
            yield return tick == 0 ? 0 : tick;
            tick += step;
        }
    }

    private static string FormatTick(AxisRange range, double value)
    {
        double magnitude = Math.Max(Math.Abs(range.Min), Math.Abs(range.Max));
        int precision = Math.Clamp((int)(Math.Log10(magnitude) - Math.Log10(range.Span)) + 4, 4, 17);
        return value.ToString($"G{precision}", CultureInfo.CurrentCulture);
    }

    private void DrawTrace(DrawingContext context, Rect area, Pen pen, IReadOnlyList<XySample> points)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            Point? last = null;
            for (int i = 0; i < points.Count; i++)
            {
                var p = points[i];
                if (p.BreakBefore)
                {
                    if (last.HasValue) path.EndFigure(false);
                    last = null;
                    if ((i + 1 == points.Count || points[i + 1].BreakBefore) && InRange(p.X, ViewRange.X) && InRange(p.Y, ViewRange.Y))
                        context.DrawEllipse(pen.Brush, null, Map(p.X, p.Y), pen.Thickness, pen.Thickness);
                    continue;
                }
                var previous = points[i - 1];
                double x1 = previous.X, y1 = previous.Y, x2 = p.X, y2 = p.Y;
                // 用业务坐标裁剪再转像素，避免极远的屏外点传入 Avalonia 几何。
                if (!ClipAxis(ref x1, ref y1, ref x2, ref y2, ViewRange.X) ||
                    !ClipAxis(ref y1, ref x1, ref y2, ref x2, ViewRange.Y)) continue;
                Point a = Map(x1, y1), b = Map(x2, y2);
                if (last != a)
                {
                    if (last.HasValue) path.EndFigure(false);
                    path.BeginFigure(a, false);
                }
                path.LineTo(b);
                last = b;
            }
            if (last.HasValue) path.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);

        Point Map(double x, double y) => new(area.X + (x - ViewRange.X.Min) / ViewRange.X.Span * area.Width,
                                             area.Bottom - (y - ViewRange.Y.Min) / ViewRange.Y.Span * area.Height);
    }

    private static bool InRange(double value, AxisRange range) => value >= range.Min && value <= range.Max;

    private static bool ClipAxis(ref double a, ref double aOther, ref double b, ref double bOther, AxisRange range)
    {
        if (a < range.Min && b < range.Min || a > range.Max && b > range.Max) return false;
        if (InRange(a, range) && InRange(b, range)) return true;
        double start = a, end = b, first = aOther, second = bOther;
        if (!InRange(a, range)) { a = Math.Clamp(a, range.Min, range.Max); aOther = Interpolate(a); }
        if (!InRange(b, range)) { b = Math.Clamp(b, range.Min, range.Max); bOther = Interpolate(b); }
        return true;
        double Interpolate(double value)
        {
            double span = end - start;
            double f = double.IsFinite(span) ? (value - start) / span : (value / 2 - start / 2) / (end / 2 - start / 2);
            return double.Lerp(first, second, f);
        }
    }
}
