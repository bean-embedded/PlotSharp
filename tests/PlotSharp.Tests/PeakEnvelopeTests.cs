using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PlotSharp.Avalonia;
using PlotSharp.Core;
using Xunit;

namespace PlotSharp.Tests;

public sealed class PeakEnvelopeTests
{
    [AvaloniaFact]
    public void DenseBandsKeepSpikesGapsIsolatedSamplesAndOffscreenExcursions()
    {
        var samples = new List<XySample>();
        for (int i = 0; i < 3200; i++)
        {
            double x = i / 16d;
            if (x is >= 138 and < 142) continue;
            double y = x switch
            {
                47.5 => 9,
                >= 72 and < 75 => 15,
                99 => 6,
                >= 80 and < 110 => double.NaN,
                _ => 2 + i % 2
            };
            samples.Add(new(x, y));
        }
        // 同列中两段有各自的 Y 范围；中间不能出现垂直连线。
        samples.AddRange([new(140.1, 1, true), new(140.2, 2), new(140.3, 8, true), new(140.4, 9)]);
        var source = new StaticXySource(samples.OrderBy(p => p.X).ToArray());
        var series = new LineSeries(source) { Stroke = Brushes.Lime, UsePeakEnvelope = true };
        var plot = new PlotView { ShowGrid = false, Series = [series] };
        plot.SetViewRange(new(new(0, 200), new(0, 10)));
        var window = new Window { Content = plot, Width = 290, Height = 278 };
        try
        {
            window.Show();
            using var bitmap = window.CaptureRenderedFrame()!;
            using var pixels = bitmap.Lock();
            Assert.True(Ink(47, 8));
            Assert.False(Ink(65, 8));
            Assert.False(Ink(73, 2.5));
            Assert.False(Ink(90, 2.5));
            Assert.True(Ink(99, 6));
            Assert.True(Ink(140, 1.5));
            Assert.False(Ink(140, 5));
            Assert.True(Ink(140, 8.5));
            bool Ink(int column, double y)
            {
                int row = 26 + (int)Math.Round((10 - y) * (plot.Bounds.Height - 78) / 10);
                int offset = row * pixels.RowBytes + (68 + column) * 4;
                return Marshal.ReadByte(pixels.Address, offset + 1) > 175 && Marshal.ReadByte(pixels.Address, offset + 2) < 128;
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ZoomedPolylineAndTranslucentBrushRemainPixelIdentical()
    {
        var points = Enumerable.Range(0, 2048).Select(i => new XySample(i, Math.Sin(i * .3))).ToArray();
        var series = new LineSeries(new StaticXySource(points)) { Stroke = Brushes.Blue };
        var plot = new PlotView { Series = [series] };
        var window = new Window { Content = plot, Width = 400, Height = 240 };
        try
        {
            window.Show();
            Assert.False(series.UsePeakEnvelope);
            plot.SetViewRange(new(new(120, 140), new(-1.2, 1.2)));
            CompareModes();
            series.Stroke = new SolidColorBrush(Color.FromArgb(128, 0, 0, 255));
            plot.SetXRange(new(0, 2048));
            CompareModes();
            void CompareModes()
            {
                series.UsePeakEnvelope = false;
                byte[] reference = Capture();
                series.UsePeakEnvelope = true;
                Assert.Equal(reference, Capture());
            }
            byte[] Capture()
            {
                using var bitmap = window.CaptureRenderedFrame()!;
                using var stream = new MemoryStream();
                bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                return stream.ToArray();
            }
        }
        finally { window.Close(); }
    }
}
