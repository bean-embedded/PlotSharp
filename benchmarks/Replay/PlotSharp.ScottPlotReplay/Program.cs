using System.Diagnostics;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using PlotSharp.Avalonia;
using PlotSharp.Core;
using PlotSharp.Replay;
using SkiaSharp;
using static PlotSharp.Replay.ReplayCase;

if (args.Length != 2 || args[0] is not ("plotsharp" or "scottplot"))
    throw new ArgumentException("Usage: <plotsharp|scottplot> <output-directory>");
var replay = new ReplayCase();
var setup = Stopwatch.GetTimestamp();
if (args[0] == "plotsharp")
{
    AppBuilder.Configure<Application>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    var group = new SynchronizedWaveformBuffer(4, Frames, Rate); group.AppendInterleaved(replay.Input);
    var view = new WaveformView { Source = group, ShowGrid = false }; view.Measure(new Size(Width,Height)); view.Arrange(new Rect(0,0,Width,Height));
    using var bitmap = new RenderTargetBitmap(new PixelSize(Width, Height), new Vector(96,96));
    replay.Run("plotsharp", args[1], setup, left => { view.SetWindow(left, Window); bitmap.Render(view); },
        path => bitmap.Save(path, PngBitmapEncoderOptions.Default));
}
else
{
    using var plot = new ScottPlot.Plot(); plot.Axes.Frameless(); plot.HideGrid(); plot.Layout.Fixed(new ScottPlot.PixelPadding(0));
    plot.DataBackground.Color = plot.FigureBackground.Color = ScottPlot.Color.FromHex(Background);
    for (int c = 0; c < 4; c++)
    {
        // 按已知缺口拆成连续 Signal，仍用原始采样编号；不会用一条直线补过丢失区间。
        int next = 0;
        while (next < Frames)
        {
            while (next < Frames && !float.IsFinite(replay.At(c, next))) next++;
            int first = next;
            while (next < Frames && float.IsFinite(replay.At(c, next))) next++;
            if (next == first) continue;
            var values = new double[next - first]; for (int i = 0; i < values.Length; i++) values[i] = replay.At(c, first + i);
            var series = plot.Add.SignalConst(values); series.Data.XOffset = first; series.Color = ScottPlot.Color.FromHex(Colors[c]); series.LineWidth = 1;
        }
    }
    using var surface = SKSurface.Create(new SKImageInfo(Width,Height));
    replay.Run("scottplot", args[1], setup, left => { plot.Axes.SetLimits(left, left + Window - 1, -1, 2); plot.Render(surface); surface.Canvas.Flush(); },
        path => { using var image = surface.Snapshot(); using var data = image.Encode(SKEncodedImageFormat.Png, 100); using var file = File.Create(path); data.SaveTo(file); });
}
