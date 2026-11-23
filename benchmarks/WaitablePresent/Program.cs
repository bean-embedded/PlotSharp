using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using System.Runtime.Versioning;
using Avalonia.Themes.Fluent;
using PlotSharp.Avalonia;
using PlotSharp.Core;
using PlotSharp.DesktopDisplay;

namespace PlotSharp.WaitablePresent;

[SupportedOSPlatform("windows")]
internal static class Program
{
    private const int Width = 2010, Height = 1158, Rate = 1_000_000, Capacity = 10 * Rate, Hz = 60, Channels = 4;
    private static long Now() => Stopwatch.GetTimestamp();
    private sealed record Frame(int id, long waitBegin, long slot, long snapshot, long drawn, long uploaded, long presentBegin, long presentEnd, int shift, int rebuilt, int copied, int hr);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 2 || !int.TryParse(args[0], out int seconds) || seconds is < 2 or > 60)
            throw new ArgumentException("Usage: seconds new-output-directory");
        string order = Environment.GetEnvironmentVariable("PLOTSHARP_FRAME_ORDER") ?? "wait-first";
        if (order is not ("wait-first" or "snapshot-first")) throw new ArgumentException("Unknown frame order");
        string transport = Environment.GetEnvironmentVariable("PLOTSHARP_FRAME_TRANSPORT") ?? "gpu";
        if (transport is not ("gpu" or "bitmap" or "plot-cache" or "columns-full" or "columns-scroll")) throw new ArgumentException("Unknown transport");
        bool columns = transport.StartsWith("columns-", StringComparison.Ordinal);
        var hwnd = Native.window_open(columns ? ColumnTarget.Width : Width, columns ? ColumnTarget.Height : Height, out var origin);
        if (hwnd == 0) throw new InvalidOperationException("Cannot create the ordinary Win32 window");
        using var stop = new CancellationTokenSource();
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { Run(hwnd, origin, seconds, args[1], order, transport, columns, stop.Token); }
            catch (Exception ex) { error = ex; }
            finally { Native.window_close(hwnd); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Native.pump_messages();
        stop.Cancel();
        thread.Join();
        if (error == null) return 0;
        Console.Error.WriteLine(error);
        return 1;
    }

    private static void Run(nint hwnd, Native.Point origin, int seconds, string directory, string order, string transport, bool columns, CancellationToken stop)
    {
        // 这一线程独占场景、位图和交换链。窗口消息和采集都有各自的线程。
        var group = new SynchronizedWaveformBuffer(Channels, Capacity, Rate);
        bool cachedPlot = transport == "plot-cache";
        PlotView? plot = null;
        if (!columns)
        {
            AppBuilder.Configure<Application>().UseSkia().UseHeadless(new() { UseHeadlessDrawing = false }).SetupWithoutStarting();
            Application.Current!.Styles.Add(new FluentTheme());
            plot = new PlotView { ShowGrid = cachedPlot };
            if (cachedPlot)
            {
                plot.XAxis.Title = "Time (s)";
                plot.YAxis.Title = "Amplitude (V)";
                RenderOptions.SetBitmapInterpolationMode(plot, BitmapInterpolationMode.None);
            }
            for (int c = 0; c < Channels; c++) plot.Series.Add(new(UniformChannelSource.FromChannel(group, c)) { UsePeakEnvelope = true });
            plot.SetViewRange(new(new(0, 10), new(-2, 5)));
            plot.Measure(new(Width, Height)); plot.Arrange(new(0, 0, Width, Height));
        }
        using var scene = cachedPlot ? new CachedPlotLayer(plot!, group, 1) : null;
        if (scene != null) plot!.TrialSeriesLayer = scene.Draw;
        var block = new float[Channels * ((Rate + Hz - 1) / Hz)];
        for (int i = 0; i < block.Length / Channels; i++)
            for (int c = 0; c < Channels; c++) block[i * Channels + c] = (float)(c + .38 * Math.Sin(i * (.01 + .002 * c)));
        for (int offset = 0; offset < Capacity;)
        {
            int count = Math.Min(Capacity - offset, block.Length / Channels);
            group.AppendInterleaved(block.AsSpan(0, count * Channels));
            offset += count;
        }
        int warmup = 2 * Hz, frames = seconds * Hz, last = warmup + frames;
        var ready = new long[last + 1];
        var colours = Enumerable.Range(0, columns || cachedPlot ? 0 : last + 1).Select(id =>
        {
            byte r = (byte)(8 + 16 * ((id >> 8) & 15)), g = (byte)(8 + 16 * ((id >> 4) & 15)), b = (byte)(8 + 16 * (id & 15));
            return (new SolidColorBrush(Color.FromRgb(r, g, b)).ToImmutable(),
                    new SolidColorBrush(Color.FromRgb((byte)(255-r), (byte)(255-g), (byte)(255-b))).ToImmutable());
        }).ToArray();
        int maxLatency = int.Parse(Environment.GetEnvironmentVariable("PLOTSHARP_MAX_LATENCY") ?? "1");
        if (maxLatency is < 1 or > 2) throw new ArgumentOutOfRangeException(nameof(maxLatency));
        int interval = int.Parse(Environment.GetEnvironmentVariable("PLOTSHARP_PRESENT_INTERVAL") ?? "1");
        if (interval is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(interval));
        using var bitmap = transport == "bitmap" ? new RenderTargetBitmap(new(Width, Height)) : null;
        using var changed = new AutoResetEvent(false);
        using var cancelWriter = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task? writer = null;
        Marshal.ThrowExceptionForHR(Native.presenter_open(hwnd, columns ? ColumnTarget.Width : Width, columns ? ColumnTarget.Height : Height, maxLatency, columns ? 1 : 0, out var presenter));
        nint pixels = 0;
        try
        {
            var target = columns ? new ColumnTarget(group, presenter, transport == "columns-scroll", Hz) : null;
            using var gpu = transport is "gpu" or "plot-cache" ? new GpuTarget(presenter, Width, Height) : null;
            if (bitmap != null) pixels = Marshal.AllocHGlobal(Width * Height * 4);
            long waitBegin = 0, slot = 0;
            void Wait()
            {
                waitBegin = Now();
                Marshal.ThrowExceptionForHR(Native.wait_slot(presenter));
                slot = Now();
            }
            Frame Draw()
            {
                if (order == "wait-first") Wait();
                long end = group.Available.End;
                // 在取得锁保护的尾点后标时，生产者可能正好在读取前完成下一次写入。
                long snapshot = Now();
                int id = (int)Math.Round((end - Capacity) * (double)Hz / Rate);
                ColumnTarget.Update update = default;
                if (target != null) update = target.Draw(end);
                else
                {
                    double right = (end - 1) / (double)Rate;
                    plot!.SetXRange(new(right - 10, right));
                    if (!cachedPlot) (plot.Series[0].Stroke, plot.Series[1].Stroke) = colours[id];
                    if (gpu != null) gpu.Draw(plot);
                    else bitmap!.Render(plot);
                }
                long drawn = Now();
                if (bitmap != null)
                {
                    bitmap.CopyPixels(new(0, 0, Width, Height), pixels, Width * Height * 4, Width * 4);
                    Native.upload_pixels(presenter, pixels, Width * 4);
                }
                long uploaded = Now();
                if (order == "snapshot-first") Wait();
                long start = Now();
                int scrollColumns = transport == "columns-scroll" && update.Copied < ColumnTarget.Width ? update.Shift : 0;
                int hr = columns ? Native.submit_columns(presenter, interval, ColumnTarget.Width, ColumnTarget.Height, scrollColumns, update.Copied)
                    : Native.submit(presenter, interval);
                long finish = Now();
                if (hr != 0) throw new InvalidOperationException($"Present returned {hr:X8}");
                return new(id, waitBegin, slot, snapshot, drawn, uploaded, start, finish, scrollColumns, update.Rebuilt, update.Copied, hr);
            }
            var records = new List<Frame>(last + 2) { Draw() };
            Directory.CreateDirectory(directory);
            void Save(string name, object value)
            {
                string path = Path.Combine(directory, name);
                using (var file = new FileStream(path + ".tmp", FileMode.CreateNew)) JsonSerializer.Serialize(file, value);
                File.Move(path + ".tmp", path);
            }
            Save("positions.json", new { x = origin.X + (columns ? ColumnTarget.Width - 1 : 68 + (cachedPlot ? ColumnTarget.Width - 2 : 960)), y0 = origin.Y + (columns ? 0 : 26) + ColumnTarget.ToY(0),
                y1 = origin.Y + (columns ? 0 : 26) + ColumnTarget.ToY(1), width = 1920, height = 1080, pid = Environment.ProcessId });
            var clock = Stopwatch.StartNew();
            while (!File.Exists(Path.Combine(directory, "observer.ready")))
            {
                stop.ThrowIfCancellationRequested();
                if (clock.Elapsed.TotalSeconds > 30) throw new TimeoutException("Desktop colour calibration failed");
                Thread.Sleep(10);
            }
            writer = Task.Run(() =>
            {
                try
                {
                    long epoch = Now();
                    for (int n = 1; n <= last; n++)
                    {
                        cancelWriter.Token.ThrowIfCancellationRequested();
                        long due = epoch + n * Stopwatch.Frequency / Hz;
                        while (Now() < due)
                        {
                            if (Stopwatch.GetElapsedTime(Now(), due).TotalMilliseconds > 2) Thread.Sleep(1);
                            else Thread.SpinWait(48);
                        }
                        int count = (int)(n * (long)Rate / Hz - (n-1L) * Rate / Hz);
                        ready[n] = Now();
                        group.AppendInterleaved(block.AsSpan(0, count * Channels));
                        changed.Set();
                    }
                }
                finally { changed.Set(); }
            });
            while (records[^1].id != last)
            {
                stop.ThrowIfCancellationRequested();
                if (writer.IsFaulted || writer.IsCanceled) writer.GetAwaiter().GetResult();
                if (!changed.WaitOne(250)) continue;
                // 去重只检查序号。交给 PlotView 的 X 范围由 Draw 内的 snapshot 时刻决定。
                if (group.Available.End == Capacity + records[^1].id * (long)Rate / Hz) continue;
                records.Add(Draw());
            }
            writer.GetAwaiter().GetResult();
            Thread.Sleep(350);
            Save("frames.json", records);
            Save("batches.json", new { order, transport, maxLatency, interval, warmup, frames, width = 1920, height = 1080, channels = Channels, hz = Hz, rate = Rate,
                capacity = Capacity, envelope = true, ready, frequency = Stopwatch.Frequency, acceptedPerChannel = group.Available.End,
                retainedPerChannel = group.Available.Count, render = records.Select(r => new { qpc = r.drawn, ms = Stopwatch.GetElapsedTime(r.snapshot,r.drawn).TotalMilliseconds }) });
        }
        finally
        {
            cancelWriter.Cancel();
            try { writer?.GetAwaiter().GetResult(); }
            finally { Marshal.FreeHGlobal(pixels); Native.presenter_close(presenter); }
        }
    }
}
