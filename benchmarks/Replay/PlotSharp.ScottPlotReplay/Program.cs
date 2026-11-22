using System.Diagnostics;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using PlotSharp.Avalonia;
using PlotSharp.Core;
using PlotSharp.Replay;
using SkiaSharp;
using static PlotSharp.Replay.ReplayCase;

bool xy = args.Length == 3 && args[2] == "xy";
if ((!xy && args.Length != 2) || args[0] is not ("plotsharp" or "plotsharp-skia" or "scottplot"))
    throw new ArgumentException("Usage: <plotsharp|plotsharp-skia|scottplot> <output-directory>");
var replay = new ReplayCase(xy);
var setup = Stopwatch.GetTimestamp();
if (args[0] != "scottplot")
{
    AppBuilder.Configure<Application>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

    var size = new Size(Width, Height);
    Avalonia.Controls.Control view;
    Action<int> setLeft;
    if (xy)
    {
        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        var chart = new PlotView { ShowGrid = false };
        for (int c = 0; c < 4; c++)
        {
            var y = new double[Frames];
            for (int i = 0; i < Frames; i++) y[i] = replay.At(c, i);
            chart.Series.Add(new(new StaticXySource(replay.XValues!, y))
            {
                StrokeThickness = 1, Stroke = Avalonia.Media.Brush.Parse(Colors[c])
            });
        }
        view = chart;
        setLeft = left => chart.SetViewRange(new(new(left, left + Window - 1), new(-1, 2)));
    }
    else
    {
        var group = new SynchronizedWaveformBuffer(4, Frames, Rate);
        group.AppendInterleaved(replay.Input);
        if (args[0] == "plotsharp-skia")
        {
            var native = new SkiaReplayView(group);
            view = native;
            setLeft = left => native.Left = left;
        }
        else
        {
            var standard = new WaveformView { Source = group, ShowGrid = false };
            view = standard;
            setLeft = left => standard.SetWindow(left, Window);
        }
    }
    view.Measure(size); view.Arrange(new Rect(size));
    using var bitmap = new RenderTargetBitmap(new PixelSize(Width, Height), new Vector(96,96));
    replay.Run(args[0], args[1], setup, left => { setLeft(left); bitmap.Render(view); },
        path => bitmap.Save(path, PngBitmapEncoderOptions.Default));
}
else
{
    using var plot = new ScottPlot.Plot();
    if (!xy) plot.Axes.Frameless();
    plot.HideGrid();
    plot.Layout.Fixed(xy ? new ScottPlot.PixelPadding(68, 22, 52, 26) : new ScottPlot.PixelPadding(0));
    plot.DataBackground.Color = plot.FigureBackground.Color = ScottPlot.Color.FromHex(xy ? "#FFFFFF" : Background);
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
            if (xy)
            {
                var series = plot.Add.SignalXY(replay.XValues![first..next], values);
                series.Color = ScottPlot.Color.FromHex(Colors[c]);
                series.LineWidth = 1;
                series.MarkerSize = 0;
            }
            else
            {
                var series = plot.Add.SignalConst(values);
                series.Data.XOffset = first;
                series.Color = ScottPlot.Color.FromHex(Colors[c]);
                series.LineWidth = 1;
            }
        }
    }
    using var surface = SKSurface.Create(new SKImageInfo(Width,Height));
    replay.Run("scottplot", args[1], setup, left => { plot.Axes.SetLimits(left, left + Window - 1, -1, 2); plot.Render(surface); surface.Canvas.Flush(); },
        path => { using var image = surface.Snapshot(); using var data = image.Encode(SKEncodedImageFormat.Png, 100); using var file = File.Create(path); data.SaveTo(file); });
}
