using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using PlotSharp.Core;
using SkiaSharp;

namespace PlotSharp.Replay;

// 仅用于固定 96 DPI、无网格的稠密回放：与生产控件共用投影、位图和坐标公式，比较绘制路径。
// 不向控件库引入 Skia 依赖，也不把离屏 CPU 实验误认为桌面 GPU 性能。
internal sealed class SkiaReplayView(SynchronizedWaveformBuffer group) : Control
{
    private static readonly IBrush BackgroundBrush = Brush.Parse(ReplayCase.Background);
    private readonly List<TracePoint>[] _traces = ReplayCase.Colors.Select(_ => new List<TracePoint>()).ToArray();
    private SKPoint[] _scratch = [];
    internal int Left { get; set; }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.DrawRectangle(BackgroundBrush, null, bounds);
        var w = group.ProjectChannels(Left, ReplayCase.Window, ReplayCase.Width, _traces);
        for (int c = 0; c < _traces.Length; c++)
        {
            var points = _traces[c];
            if (points.Count == 0) continue;
            if (_scratch.Length < points.Count) Array.Resize(ref _scratch, points.Count);
            // 这个实验只运行在 RenderTargetBitmap：Custom 在当前调用栈内绘制，但不代为 Dispose。
            // 因此本地持有到 Custom 返回；不能把这个释放时机照搬到桌面的延迟合成路径。
            using var stroke = new Stroke(bounds, SKColor.Parse(ReplayCase.Colors[c]));
            int n = 0;
            for (int i = 0; i < points.Count; i++)
            {
                var p = points[i];
                var xy = new Point((p.Index - w.Start) * bounds.Width / (w.Count - 1), (2d - p.Value) / 3 * bounds.Height);
                _scratch[n++] = new SKPoint((float)xy.X, (float)xy.Y);
                if (i + 1 < points.Count && !points[i + 1].StartsSegment) continue;
                if (n == 1) context.DrawEllipse(PlotSharp.Avalonia.WaveformView.ChannelBrush(c), null, xy, 2, 2);
                // AddPoly 立即拷贝坐标；每个连续段一次托管→原生调用。不能跨缺口拼段。
                stroke.Path.AddPoly(_scratch.AsSpan(0, n), false);
                n = 0;
            }
            context.Custom(stroke);
        }
    }

    // 每帧独占路径，绘制不依赖可复用的投影列表或暂存数组。
    private sealed class Stroke(Rect bounds, SKColor color) : ICustomDrawOperation
    {
        public SKPath Path { get; } = new();
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
        public void Dispose() => Path.Dispose();
        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>() ?? throw new NotSupportedException("Replay requires Skia.");
            using var lease = feature.Lease();
            using var paint = new SKPaint { Color = color.WithAlpha((byte)(color.Alpha * lease.CurrentOpacity)), IsAntialias = true,
                Style = SKPaintStyle.Stroke, StrokeWidth = 1, StrokeJoin = SKStrokeJoin.Miter, StrokeMiter = 10, StrokeCap = SKStrokeCap.Butt };
            lease.SkCanvas.DrawPath(Path, paint);
        }
    }
}
