using System.Diagnostics;
using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;
using OxyPlot.SkiaSharp;
using PlotSharp.Replay;
using SkiaSharp;
using static PlotSharp.Replay.ReplayCase;

bool xy = args.Length == 2 && args[1] == "xy";
if (!xy && args.Length != 1) throw new ArgumentException("Usage: <output-directory>");
var replay = new ReplayCase(xy);
var setup = Stopwatch.GetTimestamp();
var model = new PlotModel { Padding = new OxyThickness(0), PlotMargins = xy ? new OxyThickness(68, 26, 22, 52) : new OxyThickness(0),
    PlotAreaBorderThickness = new OxyThickness(0), Background = OxyColor.Parse(xy ? "#FFFFFF" : Background) };
var x = new LinearAxis { Position = AxisPosition.Bottom, IsAxisVisible = xy, Minimum = 0, Maximum = Window-1 };
model.Axes.Add(x); model.Axes.Add(new LinearAxis { Position = AxisPosition.Left, IsAxisVisible = xy, Minimum = -1, Maximum = 2 });
for (int c = 0; c < 4; c++)
{
    var series = new LineSeries { StrokeThickness = 1, Color = OxyColor.Parse(Colors[c]),
        EdgeRenderingMode = EdgeRenderingMode.PreferGeometricAccuracy, MarkerType = MarkerType.None, Decimator = Decimator.Decimate, MinimumSegmentLength = 0 };
    for (int i = 0; i < Frames; i++) series.Points.Add(new DataPoint(replay.XValues?[i] ?? i,replay.At(c,i)));
    model.Series.Add(series);
}
using var surface = SKSurface.Create(new SKImageInfo(Width,Height));
using var context = new SkiaRenderContext { SkCanvas = surface.Canvas, DpiScale = 1 };
IPlotModel plot = model; plot.Update(true);
replay.Run("oxyplot", args[0], setup, left => {
    x.Zoom(left, left+Window-1); plot.Update(false); surface.Canvas.Clear(SKColor.Parse(xy ? "#FFFFFF" : Background));
    plot.Render(context, new OxyRect(0,0,Width,Height)); surface.Canvas.Flush();
}, path => { using var image = surface.Snapshot(); using var data = image.Encode(SKEncodedImageFormat.Png,100); using var file = File.Create(path); data.SaveTo(file); });
