using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PlotSharp.Avalonia;
using PlotSharp.Core;

namespace PlotSharp.DesktopDisplay;

// 固定十秒视口的验收实现。纹理分成 64 列的不可变位图，避免 UI 改写合成线程正在读取的帧。
internal sealed class CachedPlotLayer(PlotView plot, SynchronizedWaveformBuffer group, double scale) : IDisposable
{
    private const int Width = 1920, Height = 1080, TileWidth = 64, Hz = 60;
    private readonly uint[] _tail = new uint[TileWidth * Height];
    private readonly SortedDictionary<long, Bitmap> _images = [];
    private readonly List<TracePoint>[] _points = [new(4), new(4), new(4), new(4)];
    private readonly Pen[] _pens = [new(Brushes.DarkOrange, 1, DashStyle.Dash), new(Brushes.Teal, 1, DashStyle.Dash)];
    private readonly FormattedText[] _labels = [Label("A"), Label("B")];
    private long _end, _tailTile = -1;
    internal int LastBatch { get; private set; } = -1;
    internal long ColumnsRebuilt { get; private set; }
    internal int Frames { get; private set; }
    internal readonly List<(int Batch, long Qpc)> Views = [];

    internal void Draw(DrawingContext context, Rect area)
    {
        if (Math.Round(area.Width * scale) != Width || Math.Round(area.Height * scale) != Height ||
            Math.Abs(plot.ViewRange.X.Span - 10) > 1e-9 || plot.ViewRange.Y != new AxisRange(-2, 5))
            throw new InvalidOperationException("Unexpected benchmark viewport");
        long end = 1 + (long)Math.Round(plot.ViewRange.X.Max * group.SampleRate);
        if (end < group.Capacity || end < _end) throw new InvalidOperationException("Expected a forward live window");
        long last = (end - 1) * Width / group.Capacity;
        // 已完整覆盖的历史列可直接复用。左右边界处按实际采样时间对齐坐标轴。
        long left = last + 1 - Width;
        long firstDirty = Math.Max(left, _end * Width / group.Capacity);
        if (_end != end)
        {
            while (_images.Count > 0 && _images.First().Key < left / TileWidth)
            {
                var oldest = _images.First();
                oldest.Value.Dispose();
                _images.Remove(oldest.Key);
            }
            for (long col = firstDirty; col <= last; col++)
            {
                long tile = col / TileWidth;
                if (tile != _tailTile) { Array.Clear(_tail); _tailTile = tile; }
                PaintColumn(col, end);
                if (col == last || (col + 1) % TileWidth == 0) Publish(tile);
            }
            ColumnsRebuilt += last + 1 - firstDirty;
            LastBatch = BatchNumber(end);
            // 该批第一次能够进入场景记录的最早时刻，用于约束可能的 Present。
            Views.Add((LastBatch, Stopwatch.GetTimestamp()));
            _end = end;
        }
        foreach (var (tile, image) in _images)
        {
            long start = Math.Max(left, tile * TileWidth);
            long limit = Math.Min(last + 1, (tile + 1) * TileWidth);
            double origin = (end - 1) * (double)Width / group.Capacity - Width;
            var dest = new Rect(area.X + (start - origin) / scale, area.Y, (limit - start) / scale, area.Height);
            context.DrawImage(image, new Rect(start % TileWidth, 0, limit - start, Height), dest);
        }
        // 通用 PlotView 自带指针读数线。A/B 是验收宿主的两个相对时间标记，跟随视口。
        for (int i = 0; i < 2; i++)
        {
            double x = area.X + area.Width * (i == 0 ? .25 : .75);
            context.DrawLine(_pens[i], new(x, area.Y), new(x, area.Bottom));
            context.DrawText(_labels[i], new(x + 3, i == 0 ? area.Y + 3 : area.Bottom - _labels[i].Height - 3));
        }
        Frames++;
    }

    private static FormattedText Label(string value) => new(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        Typeface.Default, 14, Brushes.DarkSlateGray);
    private long Start(long col) => (col * group.Capacity + Width - 1) / Width;
    private int BatchNumber(long end) => (int)Math.Max(0, ((end - group.Capacity) * Hz + (long)group.SampleRate - 1) / (long)group.SampleRate);
    private static int Y(float value) => (int)Math.Round((5 - (double)value) * Height / 7);

    private void PaintColumn(long col, long end)
    {
        int x = (int)(col % TileWidth);
        for (int y = 0; y < Height; y++) _tail[y * TileWidth + x] = 0;
        long start = Start(col), limit = Math.Min(end, Start(col + 1));
        int count = checked((int)(limit - start));
        var range = group.ProjectChannels(start, count, 1, _points);
        if (range.Start != start || range.Count != count) throw new InvalidOperationException("Missing column data");
        int batch = BatchNumber(limit);
        uint colour = (uint)(0x080808 + ((batch & 15) << 4) + ((batch & 240) << 8) + ((batch & 3840) << 12));
        for (int ch = 0; ch < _points.Length; ch++)
        {
            uint rgb = ch switch { 0 => colour, 1 => 0xffffff ^ colour, 2 => 0x35cdb1, _ => 0xffad42 };
            var points = _points[ch];
            for (int i = 0; i < points.Count;)
            {
                int top = Y(points[i++].Value), bottom = top;
                while (i < points.Count && !points[i].StartsSegment)
                {
                    int y = Y(points[i++].Value);
                    top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                }
                for (int y = Math.Max(0, top); y <= Math.Min(Height - 1, bottom); y++) _tail[y * TileWidth + x] = 0xff000000 | rgb;
            }
        }
    }

    private void Publish(long tile)
    {
        var pin = GCHandle.Alloc(_tail, GCHandleType.Pinned);
        try
        {
            var bitmap = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pin.AddrOfPinnedObject(), new(TileWidth, Height), new(96, 96), TileWidth * 4);
            if (_images.Remove(tile, out var old)) old.Dispose();
            _images.Add(tile, bitmap);
        }
        finally { pin.Free(); }
    }

    public void Dispose() { foreach (var image in _images.Values) image.Dispose(); }
}
