using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using System.Runtime.Versioning;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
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
        bool preview = args is ["--preview"];
        int seconds = 60;
        if (!preview && (args.Length != 2 || !int.TryParse(args[0], out seconds) || seconds is < 2 or > 60))
            throw new ArgumentException("Usage: seconds new-output-directory, or --preview");
        string? directory = preview ? null : args[1];
        string order = preview ? "wait-first" : Environment.GetEnvironmentVariable("PLOTSHARP_FRAME_ORDER") ?? "wait-first";
        if (order is not ("wait-first" or "snapshot-first")) throw new ArgumentException("Unknown frame order");
        string transport = preview ? "plot-cache" : Environment.GetEnvironmentVariable("PLOTSHARP_FRAME_TRANSPORT") ?? "gpu";
        if (transport is not ("gpu" or "bitmap" or "plot-cache" or "columns-full" or "columns-scroll")) throw new ArgumentException("Unknown transport");
        string mode = preview ? "mouse" : Environment.GetEnvironmentVariable("PLOTSHARP_FRAME_POINTER") ?? "off";
        if (mode is not ("off" or "mouse" or "sweep") || (mode != "off" && transport != "plot-cache"))
            throw new ArgumentException("Use off, or mouse/sweep with plot-cache");
        var pointer = mode == "off" ? null : new FramePointer(mode == "sweep");
        bool columns = transport.StartsWith("columns-", StringComparison.Ordinal);
        string host = preview ? "embedded" : Environment.GetEnvironmentVariable("PLOTSHARP_FRAME_HOST") ?? "standalone";
        if (host == "embedded" && transport == "plot-cache" && order == "wait-first")
            return EmbeddedTrial.Start(args, (hwnd, origin, stop) =>
                Run(hwnd, origin, seconds, directory, order, transport, false, pointer, stop, true), pointer);
        if (host != "standalone") throw new ArgumentException("Embedded requires plot-cache and wait-first");
        var hwnd = Native.window_open(columns ? ColumnTarget.Width : Width, columns ? ColumnTarget.Height : Height, out var origin);
        if (hwnd == 0) throw new InvalidOperationException("Cannot create the ordinary Win32 window");
        if (pointer != null) Native.window_set_pointer(hwnd, pointer.Sink);
        using var stop = new CancellationTokenSource();
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { Run(hwnd, origin, seconds, directory, order, transport, columns, pointer, stop.Token); }
            catch (Exception ex) { error = ex; }
            finally { Native.window_close(hwnd); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Native.pump_messages();
        stop.Cancel();
        thread.Join();
        GC.KeepAlive(pointer);
        if (error == null) return 0;
        Console.Error.WriteLine(error);
        return 1;
    }

    private static void Run(nint hwnd, Native.Point origin, int seconds, string? directory, string order, string transport, bool columns, FramePointer? pointer, CancellationToken stop, bool embedded = false)
    {
        // 嵌入时 Avalonia 对象归 UI 线程，等待槽位和采集各在线程池工作。
        T Scene<T>(Func<T> action) => embedded ? Dispatcher.UIThread.Invoke(action, DispatcherPriority.Render) : action();
        var group = new SynchronizedWaveformBuffer(Channels, Capacity, Rate);
        bool cachedPlot = transport == "plot-cache";
        PlotView? plot = columns ? null : Scene(() =>
        {
            if (!embedded)
            {
                AppBuilder.Configure<Application>().UseSkia().UseHeadless(new() { UseHeadlessDrawing = false }).SetupWithoutStarting();
                Application.Current!.Styles.Add(new FluentTheme());
            }
            var view = new PlotView { ShowGrid = cachedPlot };
            if (cachedPlot)
            {
                view.XAxis.Title = "Time (s)";
                view.YAxis.Title = "Amplitude (V)";
                RenderOptions.SetBitmapInterpolationMode(view, BitmapInterpolationMode.None);
            }
            for (int c = 0; c < Channels; c++) view.Series.Add(new(UniformChannelSource.FromChannel(group, c)) { UsePeakEnvelope = true });
            view.SetViewRange(new(new(0, 10), new(-2, 5)));
            view.Measure(new(Width, Height)); view.Arrange(new(0, 0, Width, Height));
            return view;
        });
        var scene = cachedPlot ? Scene(() =>
        {
            var layer = new CachedPlotLayer(plot!, group, 1);
            plot!.TrialSeriesLayer = (context, area) =>
            {
                layer.Draw(context, area);
                if (pointer != null) plot.DrawSampleCursor(context);
            };
            return layer;
        }) : null;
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
        int maxLatency = directory == null ? 1 : int.Parse(Environment.GetEnvironmentVariable("PLOTSHARP_MAX_LATENCY") ?? "1");
        if (maxLatency is < 1 or > 2) throw new ArgumentOutOfRangeException(nameof(maxLatency));
        int interval = directory == null ? 0 : int.Parse(Environment.GetEnvironmentVariable("PLOTSHARP_PRESENT_INTERVAL") ?? "1");
        if (interval is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(interval));
        using var bitmap = transport == "bitmap" ? new RenderTargetBitmap(new(Width, Height)) : null;
        using var changed = new AutoResetEvent(false);
        using var cancelWriter = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task? writer = null, sweep = null;
        Marshal.ThrowExceptionForHR(Native.presenter_open(hwnd, columns ? ColumnTarget.Width : Width, columns ? ColumnTarget.Height : Height, maxLatency, columns ? 1 : 0, out var presenter));
        nint pixels = 0;
        GpuTarget? gpu = null;
        try
        {
            var target = columns ? new ColumnTarget(group, presenter, transport == "columns-scroll", Hz) : null;
            gpu = transport is "gpu" or "plot-cache" ? Scene(() => new GpuTarget(presenter, Width, Height)) : null;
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
                return Scene(DrawReady);
            }
            Frame DrawReady()
            {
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
                    pointer?.Sample(plot, id);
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
            void Save(string name, object value)
            {
                if (directory == null) return;
                string path = Path.Combine(directory, name);
                using (var file = new FileStream(path + ".tmp", FileMode.CreateNew)) JsonSerializer.Serialize(file, value);
                File.Move(path + ".tmp", path);
            }
            if (directory != null) Directory.CreateDirectory(directory);
            Save("positions.json", new { x = origin.X + (columns ? ColumnTarget.Width - 1 : 68 + (cachedPlot ? ColumnTarget.Width - 2 : 960)), y0 = origin.Y + (columns ? 0 : 26) + ColumnTarget.ToY(0),
                y1 = origin.Y + (columns ? 0 : 26) + ColumnTarget.ToY(1), width = 1920, height = 1080, pid = Environment.ProcessId });
            var clock = Stopwatch.StartNew();
            while (directory != null && !File.Exists(Path.Combine(directory, "observer.ready")))
            {
                stop.ThrowIfCancellationRequested();
                if (clock.Elapsed.TotalSeconds > 30) throw new TimeoutException("Desktop colour calibration failed");
                Thread.Sleep(10);
            }
            if (pointer?.Sweep == true) sweep = Task.Run(() => pointer.SendSweep(hwnd, cancelWriter.Token));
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
                if (sweep?.IsFaulted == true) sweep.GetAwaiter().GetResult();
                if (writer.IsFaulted || writer.IsCanceled) writer.GetAwaiter().GetResult();
                if (!changed.WaitOne(250)) continue;
                // 去重只检查序号。交给 PlotView 的 X 范围由 Draw 内的 snapshot 时刻决定。
                if (group.Available.End == Capacity + records[^1].id * (long)Rate / Hz) continue;
                records.Add(Draw());
            }
            writer.GetAwaiter().GetResult();
            cancelWriter.Cancel();
            sweep?.GetAwaiter().GetResult();
            Thread.Sleep(350);
            if (pointer != null) Save("cursor.json", pointer.Report());
            Save("frames.json", records);
            Save("batches.json", new { order, transport, embedded, pointerMode = pointer == null ? "off" : pointer.Sweep ? "sweep" : "mouse", maxLatency, interval, warmup, frames, width = 1920, height = 1080, channels = Channels, hz = Hz, rate = Rate,
                capacity = Capacity, envelope = true, ready, frequency = Stopwatch.Frequency, acceptedPerChannel = group.Available.End,
                retainedPerChannel = group.Available.Count, render = records.Select(r => new { qpc = r.drawn, ms = Stopwatch.GetElapsedTime(r.snapshot,r.drawn).TotalMilliseconds }) });
        }
        finally
        {
            cancelWriter.Cancel();
            try
            {
                try { writer?.GetAwaiter().GetResult(); }
                finally { sweep?.GetAwaiter().GetResult(); }
            }
            finally
            {
                try { Scene(() => { scene?.Dispose(); gpu?.Dispose(); return true; }); }
                finally { Marshal.FreeHGlobal(pixels); Native.presenter_close(presenter); }
            }
        }
    }
}
