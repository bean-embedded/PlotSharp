using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Themes.Fluent;
using PlotSharp.Avalonia;
using PlotSharp.Core;

AppBuilder.Configure<Application>().UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
Application.Current!.Styles.Add(new FluentTheme());
using var metrics = new MeterListener();
int appends = 0, renders = 0;
long coalesced = 0;
metrics.InstrumentPublished = (instrument, listener) =>
{
    if (instrument.Name is "plotsharp.xy.append.duration" or "plotsharp.xy.render.duration" or "plotsharp.refresh.coalesced")
        listener.EnableMeasurementEvents(instrument);
};
metrics.SetMeasurementEventCallback<double>((instrument, value, _, _) =>
{
    if (value < 0) throw new InvalidDataException("Negative duration.");
    if (instrument.Name == "plotsharp.xy.append.duration") appends++;
    else renders++;
});
metrics.SetMeasurementEventCallback<long>((_, count, _, _) => coalesced += count);
metrics.Start();
var source = new StreamingXySource(32);
var watch = Stopwatch.StartNew();
using var process = Process.GetCurrentProcess();
var window = Open(source);
try
{
    // 实际记录宿主进程的工作集和相对时间，将返回后的采集数组立即复用。
    var batch = new XySample[8];
    for (int i = 0; i < batch.Length; i++)
    {
        process.Refresh();
        batch[i] = new(watch.Elapsed.TotalSeconds, process.WorkingSet64 / 1048576.0);
        Thread.Sleep(5);
    }
    source.Append(batch.AsSpan(0, 4));
    source.Append(batch.AsSpan(4));
    var expected = batch[^1];
    Array.Clear(batch);
    var view = (PlotView)window.Content!;
    view.FollowLatest(1);
    view.PauseFollowing();
    var capture = source.CaptureRange(view.ViewRange.X);
    if (capture.Samples.Count != 8 || capture.Samples[^1] != expected)
        throw new InvalidDataException("Capture did not retain the recorded batch.");
    File.WriteAllLines(args[0], Enumerable.Range(0, capture.Samples.Count).Select(i =>
        string.Create(CultureInfo.InvariantCulture, $"{capture.Samples[i].X:R},{capture.Samples[i].Y:R}")));
}
finally { window.Close(); }

// 重开页签，从实际保存的文件恢复记录，使用原始曲线读数核对显示数据。
var rows = File.ReadAllLines(args[0]).Select(line => line.Split(','))
    .Select(row => new XySample(double.Parse(row[0], CultureInfo.InvariantCulture),
        double.Parse(row[1], CultureInfo.InvariantCulture))).ToArray();
var history = new StaticXySource(rows);
var replay = Open(history);
try
{
    var plot = (PlotView)replay.Content!;
    plot.FitToData();
    using var frame = replay.CaptureRenderedFrame() ?? throw new InvalidOperationException("No rendered frame.");
    if (frame.PixelSize.Width < 300 || !history.TryGetNearestSample(rows[^1].X, out var p) || p != rows[^1])
        throw new InvalidDataException("Replay did not restore the measured samples.");
    plot.IsSampleCursorEnabled = true;
    replay.MouseMove(new Point(plot.Bounds.Width / 2, plot.Bounds.Height / 2));
    using var cursorFrame = replay.CaptureRenderedFrame();
    if (plot.SampleCursor is not { } cursor || !history.TryGetNearestSample(cursor.X, out var raw) || cursor.Readings.Single().Sample != raw)
        throw new InvalidDataException("Package cursor did not read the original recording.");
    if (appends != 2 || renders == 0 || coalesced == 0) throw new InvalidDataException("Missing host diagnostics.");
    Console.WriteLine($"Package smoke passed. Recorded {rows.Length} working-set samples, rendered {frame.PixelSize}.");
}
finally { replay.Close(); }

static Window Open(XySource source)
{
    var plot = new PlotView { UseWindowsPresentation = true };
    plot.Series.Add(new(source) { Name = "进程工作集" });
    plot.XAxis.Title = "经过时间 (s)";
    plot.YAxis.Title = "工作集 (MiB)";
    var window = new Window { Content = plot, Width = 640, Height = 360 };
    window.Show();
    return window;
}
