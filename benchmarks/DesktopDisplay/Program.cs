using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using PlotSharp.Avalonia;
using PlotSharp.Core;

namespace PlotSharp.DesktopDisplay;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is not ["--lifecycle"] && (args.Length is < 2 or > 3 || (args.Length == 3 && args[2] != "--fullscreen-host") ||
            !int.TryParse(args[0], out int seconds) || seconds is < 2 or > 60))
            throw new ArgumentException("Usage: <seconds 2..60> <new report directory> [--fullscreen-host]");
        var platform = new Win32PlatformOptions();
        platform.CompositionMode = [Win32CompositionMode.LowLatencyDxgiSwapChain, .. platform.CompositionMode];
        return AppBuilder.Configure<DisplayApp>().UsePlatformDetect().With(platform).StartWithClassicDesktopLifetime(args);
    }
}

public sealed class DisplayApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args!;
            bool lifecycle = args is ["--lifecycle"];
            string scenario = Environment.GetEnvironmentVariable("PLOTSHARP_PLOT_TRIAL") ?? "standard";
            if (scenario is not ("standard" or "idle" or "sweep" or "product") || (scenario != "standard" && args.Length == 3))
                throw new ArgumentException("Expected standard, or a windowed idle/sweep cache trial");
            bool cached = scenario is "idle" or "sweep";
            var plot = new PlotView { ShowGrid = scenario != "standard", IsHitTestVisible = lifecycle || scenario != "standard", IsSampleCursorEnabled = scenario != "standard", UseWindowsPresentation = scenario == "product" };
            var window = new Window { Title = "PlotSharp · 桌面呈现验收", Content = plot, CanResize = false, Topmost = true,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, Width = 1000, Height = 700 };
            bool fullscreenHost = args.Length == 3;
            window.Opened += async (_, _) =>
            {
                try
                {
                    if (lifecycle) await WindowsLifecycle.Run(window, plot);
                    else await Measure(window, plot, int.Parse(args[0]), args[1], fullscreenHost, scenario);
                    desktop.Shutdown();
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); desktop.Shutdown(1); }
            };
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static async Task Measure(Window window, PlotView plot, int seconds, string directory, bool fullscreenHost, string scenario)
    {
        const int channels = 4, rate = 1_000_000, capacity = 10 * rate, hz = 60;
        const bool envelope = true;
        double scale = window.RenderScaling;
        window.Width = 90 + 1920 / scale;
        window.Height = 78 + 1080 / scale;
        var group = new SynchronizedWaveformBuffer(channels, capacity, rate);
        for (int c = 0; c < channels; c++) plot.Series.Add(new(UniformChannelSource.FromChannel(group, c)) { UsePeakEnvelope = envelope });
        plot.SetViewRange(new(new(0, 10), new(-2, 5)));
        var block = new float[channels * ((rate + hz - 1) / hz)];
        for (int i = 0; i < block.Length / channels; i++)
            for (int c = 0; c < channels; c++) block[channels * i + c] = (float)(c + .38 * Math.Sin(i * (.01 + .002 * c)));
        await Task.Run(() =>
        {
            for (int i = 0; i < capacity;)
            {
                int count = Math.Min(capacity - i, block.Length / channels);
                group.AppendInterleaved(block.AsSpan(0, count * channels));
                i += count;
            }
        });
        bool cached = scenario is "idle" or "sweep";
        using var layer = cached ? new CachedPlotLayer(plot, group, scale) : null;
        if (layer != null)
        {
            plot.XAxis.Title = "Time (s)";
            plot.YAxis.Title = "Amplitude (V)";
            RenderOptions.SetBitmapInterpolationMode(plot, BitmapInterpolationMode.None);
            plot.TrialSeriesLayer = layer.Draw;
        }
        var brushes = new (IBrush First, IBrush Second)[4096];
        for (int n = 0; n < brushes.Length; n++)
        {
            byte r = (byte)(8 + 16 * ((n >> 8) & 15)), g = (byte)(8 + 16 * ((n >> 4) & 15)), b = (byte)(8 + 16 * (n & 15));
            brushes[n] = (new SolidColorBrush(Color.FromRgb(r, g, b)).ToImmutable(),
                new SolidColorBrush(Color.FromRgb((byte)(255-r), (byte)(255-g), (byte)(255-b))).ToImmutable());
        }
        void Mark(int id) { plot.Series[0].Stroke = brushes[id].First; plot.Series[1].Stroke = brushes[id].Second; }
        if (!cached) Mark(0);
        // 两路曲线本身携带互补色批号。颜色和横轴右端在一次 UI 调用内更新，由同一次 PlotView.Render 记录。
        if (!cached) plot.ViewRangeChanged += (_, e) =>
        {
            long index = (long)Math.Round(e.Current.X.Max * rate);
            int id = (int)Math.Round((index + 1 - capacity) * (double)hz / rate);
            Mark(id);
        };
        plot.FollowLatest(10);
        await Task.Delay(300);
        int width = (int)Math.Round((plot.Bounds.Width - 90) * scale), height = (int)Math.Round((plot.Bounds.Height - 78) * scale);
        if (width != 1920 || height != 1080) throw new InvalidOperationException($"Observed plot {width} x {height}");
        PixelPoint ProbePixel(double y) => plot.PointToScreen(new(68 + (plot.Bounds.Width - 90) * (cached ? 1 : scenario == "product" ? .96 : .5) - (cached ? 2 / scale : 0), 26 + (5-y)/7*(plot.Bounds.Height-78)));
        var firstPixel = ProbePixel(0); var secondPixel = ProbePixel(1);
        if (scenario == "product" && !plot.IsWindowsPresentationActive) throw new InvalidOperationException("Windows presentation did not start");
        var pointer = scenario != "standard" ? new PlotPointerTrial(window, plot) : null;
        Directory.CreateDirectory(directory);
        void Save(string name, object value)
        {
            string path = Path.Combine(directory, name);
            using (var file = new FileStream(path + ".tmp", FileMode.CreateNew)) JsonSerializer.Serialize(file, value);
            File.Move(path + ".tmp", path);
        }
        Save("positions.json", new { x = firstPixel.X, y0 = firstPixel.Y, y1 = secondPixel.Y, width, height, scale, pid = Environment.ProcessId });
        // 观察器读到预填画面的 0 号色后才启动计时，避免把启动延迟或错误输出算成首帧。
        var wait = Stopwatch.StartNew();
        while (!File.Exists(Path.Combine(directory,"observer.ready")))
        {
            if (wait.Elapsed.TotalSeconds > 30) throw new TimeoutException("Desktop observer did not see the calibration colours.");
            await Task.Delay(25);
        }
        if (fullscreenHost)
        {
            // 校准器在窗口状态下退出，然后扩展宿主表面。固定曲线物理尺寸，分开记录两种面积。
            plot.Width = plot.Bounds.Width;
            plot.Height = plot.Bounds.Height;
            plot.HorizontalAlignment = HorizontalAlignment.Center;
            plot.VerticalAlignment = VerticalAlignment.Center;
            window.WindowState = WindowState.FullScreen;
            await Task.Delay(500);
            var screen = window.Screens.ScreenFromWindow(window) ?? throw new InvalidOperationException("Missing screen");
            int surfaceWidth = (int)Math.Round(window.ClientSize.Width * window.RenderScaling);
            int surfaceHeight = (int)Math.Round(window.ClientSize.Height * window.RenderScaling);
            if (surfaceWidth != screen.Bounds.Width || surfaceHeight != screen.Bounds.Height ||
                (int)Math.Round((plot.Bounds.Width - 90) * window.RenderScaling) != width ||
                (int)Math.Round((plot.Bounds.Height - 78) * window.RenderScaling) != height)
                throw new InvalidOperationException("Unexpected fullscreen surface or plot dimensions");
            Save("surface.json", new { surfaceWidth, surfaceHeight, width, height });
        }
        var timings = new List<(long Qpc, double Ms)>();
        using var meter = new MeterListener();
        meter.InstrumentPublished = (i, l) => { if (i.Name == "plotsharp.xy.render.duration") l.EnableMeasurementEvents(i); };
        meter.SetMeasurementEventCallback<double>((_, ms, _, _) => timings.Add((Stopwatch.GetTimestamp(),ms)));
        meter.Start();
        int warmup = hz * 2, frames = seconds * hz;
        long[] ready = new long[1 + warmup + frames];
        using var stopSweep = new CancellationTokenSource();
        var sweep = scenario is "sweep" or "product" ? Task.Run(() => pointer!.Sweep(stopSweep.Token)) : Task.FromResult(0);
        try
        {
            await Task.Run(() =>
            {
                long epoch = Stopwatch.GetTimestamp();
                for (int n = 1; n < ready.Length; n++)
                {
                    long due = epoch + n * Stopwatch.Frequency / hz;
                    while (Stopwatch.GetTimestamp() < due)
                    {
                        if (Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(),due).TotalMilliseconds > 2) Thread.Sleep(1);
                        else Thread.SpinWait(48);
                    }
                    int count = (int)(n * (long)rate / hz - (n - 1L) * rate / hz);
                    ready[n] = Stopwatch.GetTimestamp();
                    group.AppendInterleaved(block.AsSpan(0, count * channels));
                }
            });
        }
        finally { stopSweep.Cancel(); }
        int sent = await sweep;
        await Task.Delay(350);
        if (scenario == "product")
        {
            if (!plot.IsWindowsPresentationActive || pointer!.Readouts.Count < seconds || group.Available.Count != capacity ||
                group.Available.End != capacity + (long)(frames + warmup) * rate / hz) throw new InvalidOperationException("Incomplete product sweep");
            Save("product.json", new { sent, readouts = pointer.Readouts.Count, active = plot.IsWindowsPresentationActive, accepted = group.Available.End });
        }
        if (layer != null && pointer != null)
        {
            long first = ready[warmup + 1], last = ready[^1];
            var moves = pointer.Moves.Where(m => m.Time >= first && m.Time <= last).ToArray();
            int otherMoves = pointer.OtherMoves.Count(t => t >= first && t <= last);
            int exits = pointer.Exits.Count(t => t >= first && t <= last);
            int otherExits = pointer.OtherExits.Count(t => t >= first && t <= last);
            var reads = pointer.Readouts.Where(t => t >= first && t <= last).ToArray();
            if (layer.LastBatch != frames + warmup || group.Available.Count != capacity ||
                group.Available.End != capacity + (long)(frames + warmup) * rate / hz ||
                (scenario == "sweep" ? exits != 0 || reads.Length == 0 || moves.Length < seconds || moves.Max(m => m.X) - moves.Min(m => m.X) < width / scale / 2 : otherMoves != 0 || moves.Length != 0))
                throw new InvalidOperationException($"Incomplete {scenario} load: batch={layer.LastBatch}, moves={moves.Length}, readouts={reads.Length}");
            Save("interaction.json", new { scenario, sent, exits, otherMoves, otherExits, pointerInput = "routed", moveQpc = moves.Select(m => m.Time), readQpc = reads,
                layer.Frames, views = layer.Views.Select(v => new { id = v.Batch, qpc = v.Qpc }), layer.ColumnsRebuilt, layer.LastBatch, acceptedPerChannel = group.Available.End,
                retainedPerChannel = group.Available.Count, plot.ShowGrid, plot.IsSampleCursorEnabled, hostMarkers = 2 });
            plot.TrialSeriesLayer = null;
        }
        Save("batches.json", new { warmup, frames, width, height, rate, hz, channels, capacity, envelope, fullscreenHost, transport = cached ? "plot-columns-full" : scenario == "product" ? "plot-windows" : "standard", frequency = Stopwatch.Frequency, ready,
            render = timings.Select(t => new { qpc = t.Qpc, ms = t.Ms }).ToArray() });
    }
}
