using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PlotSharp.Avalonia;
using PlotSharp.Core;
using Xunit;

namespace PlotSharp.Tests;

public sealed class SampleMarkerTests
{
    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void ZoomedIsolatedMarkersMatchIndividualEllipses(double outputScale)
    {
        // 交替放置有效样本和缺口，让笔迹只来自标记；单靠折线不能让本测试误过。
        // 包含非整数中心、水平裁切的首尾圆、与上边缘相交的圆，以及完全离开视口的圆。
        const int n = 45, width = 400, height = 80;
        var values = Enumerable.Range(0, n).Select(i => i % 2 != 0 ? float.NaN : (float)(.5 + Math.Sin(i * .34))).ToArray();
        values[2] = 2.02f; values[4] = -50f;
        var source = new WaveformBuffer(n, 1000);
        source.Append(values);
        var view = new WaveformView { Source = source.Freeze(), ShowGrid = false, BatchSampleMarkers = true };
        var size = new Size(width, height);
        view.Measure(size); view.Arrange(new Rect(size));
        var px = new PixelSize((int)(width * outputScale), (int)(height * outputScale));
        var dpi = new Vector(96 * outputScale, 96 * outputScale);
        using var actual = new RenderTargetBitmap(px, dpi);
        using (var c = actual.CreateDrawingContext()) view.Render(c);
        using var expected = new RenderTargetBitmap(px, dpi);
        using (var c = expected.CreateDrawingContext())
        {
            c.DrawRectangle(Brush.Parse("#10191F"), null, new Rect(size));
            for (int i = 0; i < n; i += 2)
                c.DrawEllipse(WaveformView.ChannelBrush(0), null,
                    new Point(i * (double)width / (n - 1), (2.0 - values[i]) / 3 * height), 2, 2);
        }

        byte[] a = Pixels(actual), b = Pixels(expected);
        // 用绿色通道衡量覆盖率（BGRA/RGBA 都在偏移 1）。逐标记检查，而非用大片相同背景稀释差异。
        for (int i = 0; i < n; i += 2)
        {
            int left = Math.Max(0, (int)Math.Ceiling((i - 1) * (double)px.Width / (n - 1)));
            int right = Math.Min(px.Width, (int)Math.Ceiling((i + 1) * (double)px.Width / (n - 1)));
            long error = 0, coverage = 0;
            for (int y = 0; y < px.Height; y++)
            for (int x = left; x < right; x++)
            {
                int at = (y * px.Width + x) * 4 + 1;
                error += Math.Abs(a[at] - b[at]); coverage += b[at] - 0x19;
            }
            if (i != 4) Assert.True(coverage > 0, $"Empty reference marker at {i}");
            Assert.True(error <= .16 * coverage, $"Marker {i} at {outputScale}x: error={error}, ink={coverage}");
        }
    }

    [AvaloniaFact]
    public void ZoomCullingRejectsOnlyTracesEntirelyOnOneSide()
    {
        // 画在比控件大的位图中：裁切关闭时，位于控件外的线仍应有墨迹。
        // 一条从上方跨到下方的线，即使两个端点都看不见，也绝不能被整路剔除。
        const int w = 300, h = 90;
        var data = new float[25];
        var source = new WaveformBuffer(32, 1);
        var view = new WaveformView { ShowGrid = false };
        Assert.False(view.BatchSampleMarkers);
        view.Measure(new(w, h)); view.Arrange(new Rect(0, 0, w, h));
        foreach (bool batch in new[] { false, true })
        {
            view.BatchSampleMarkers = batch;
            foreach (float level in new[] { -2f, 3f })
            {
                Array.Fill(data, level);
                byte[] Hidden(bool clip)
                {
                    source.Append(data); view.Source = source.Freeze(); view.SetWindow(null, data.Length);
                    view.ClipToBounds = clip;
                    using var frame = new RenderTargetBitmap(new PixelSize(w, h + 100));
                    using (var c = frame.CreateDrawingContext())
                    using (c.PushTransform(Matrix.CreateTranslation(0, 50))) view.Render(c);
                    return Pixels(frame);
                }
                // 默认纵轴 [-1, 2]，level=-2 / 3 分别位于下边 / 上边外 30 DIP。
                int y = (int)((2 - level) / 3.0 * h) + 50;
                Assert.Equal(0, Hidden(true)[(y * w + 150) * 4 + 1]);
                Assert.True(Hidden(false)[(y * w + 150) * 4 + 1] > 70);
            }
            Array.Fill(data, 3f); Array.Fill(data, -2f, 12, data.Length - 12);
            source.Append(data); view.Source = source.Freeze(); view.SetWindow(null, data.Length); view.ClipToBounds = true;
            using var crossing = new RenderTargetBitmap(new PixelSize(w, h));
            using (var c = crossing.CreateDrawingContext()) view.Render(c);
            var pixels = Pixels(crossing);
            Assert.Contains(Enumerable.Range(136, 15), x => pixels[(h / 2 * w + x) * 4 + 1] > 70);
        }
    }

    private static byte[] Pixels(RenderTargetBitmap bitmap)
    {
        var size = bitmap.PixelSize;
        var bytes = new byte[size.Width * size.Height * 4];
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try { bitmap.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), bytes.Length, size.Width * 4); }
        finally { handle.Free(); }
        return bytes;
    }
}
