using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PlotSharp.Avalonia;
using PlotSharp.Samples;

namespace PlotSharp.Demo.Stress;

internal sealed class StressWindow : Window
{
    private readonly WaveformView _view = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _start;
    private readonly StressOptions _options;
    private CancellationTokenSource? _active;

    internal StressWindow(StressOptions options)
    {
        _options = options;
        Title = options.LowLatency ? "PlotSharp · 四通道实时压力测试（优先低延迟）" : "PlotSharp · 四通道实时压力测试"; WindowState = WindowState.Maximized;
        _start = new Button { Content = $"开始 {options.Seconds} 秒压测", HorizontalAlignment = HorizontalAlignment.Left };
        _status.Text = "每路 1 MSa/s，保留并显示最近 10 秒；点击开始才分配历史缓冲。请保持窗口可见。";
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), Margin = new Thickness(8) };
        Grid.SetRow(_status, 1); Grid.SetRow(_view, 2);
        layout.Children.Add(_start); layout.Children.Add(_status); layout.Children.Add(_view); Content = layout;
        Opened += (_, _) => { if (options.AutoExit) Start(); };
        _start.Click += (_, _) => Start();
        Closed += (_, _) => _active?.Cancel();
    }

    private async void Start()
    {
        if (_active is not null) return;
        using var stop = new CancellationTokenSource();
        _active = stop; _start.IsEnabled = false; CanResize = false;
        int exitCode = 0;
        try { await Run(stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
        catch (Exception e) { _status.Text = "压测失败：" + e.Message; Console.Error.WriteLine(e); exitCode = 1; }
        finally { _active = null; _start.IsEnabled = true; _view.IsHitTestVisible = true; CanResize = true; }
        if (_options.AutoExit && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown(exitCode);
    }

    private async Task Run(CancellationToken ct)
    {
        _view.Source = null; _view.IsHitTestVisible = false;
        _view.MaxWidth = 1920 / RenderScaling; _view.MaxHeight = 1080 / RenderScaling;
        _status.Text = "正在填满 4 × 1000 万点历史，然后预热实时滚动 2 秒…";
        var source = await Task.Run(() => { var s = new StressFeed(); s.Prefill(ct); return s; }, ct);
        ct.ThrowIfCancellationRequested();
        _view.Source = source.Buffer; _view.SetWindow(null, StressFeed.Capacity);
        await Task.Run(() => source.Run(2, ct), ct);

        var frames = new List<RecordedFrame>(_options.Seconds * StressFeed.BatchesPerSecond + 4);
        long lastEnd = _view.VisibleWindow.End;
        double? projection = null, geometryMs = null;
        long? pendingRequest = null, requested = null, renderBegin = null;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if ((instrument.Meter.Name, instrument.Name) is ("Avalonia.Diagnostic.Meter", "avalonia.ui.render.time")
                or ("PlotSharp.Core", "plotsharp.project.locked") or ("PlotSharp.Avalonia", "plotsharp.geometry.record"
                    or "plotsharp.refresh.request.timestamp" or "plotsharp.render.begin.timestamp"))
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, tick, _, _) =>
        {
            if (!Dispatcher.UIThread.CheckAccess()) return;
            // 同一绘图区在一次 Render 前可能收到多个失效请求，只认第一个；布局导致的帧不伪造请求。
            if (instrument.Name == "plotsharp.refresh.request.timestamp") pendingRequest ??= tick;
            else { requested = pendingRequest; pendingRequest = null; renderBegin = tick; }
        });
        listener.SetMeasurementEventCallback<double>((instrument, recordMs, _, _) =>
        {
            // 压测进程只有一个绘图区。两个阶段在同一次 UI Render 内同步报告，随后随 Avalonia 记录一起取走。
            if (!Dispatcher.UIThread.CheckAccess()) return;
            if (instrument.Name == "plotsharp.project.locked") { projection = recordMs; return; }
            if (instrument.Name == "plotsharp.geometry.record") { geometryMs = recordMs; return; }
            var stages = (projection, geometryMs, requested, renderBegin);
            requested = renderBegin = null;
            projection = geometryMs = null;
            // 只旁听 UI 绘制记录完成。状态栏刷新不算数据帧，也不为测量主动请求重绘。
            var w = _view.VisibleWindow;
            if (w.End == lastEnd) return;
            lastEnd = w.End;
            frames.Add(new(w, Stopwatch.GetTimestamp(), recordMs, (int)Math.Ceiling(_view.Bounds.Width * RenderScaling),
                (int)Math.Ceiling(_view.Bounds.Height * RenderScaling), stages.projection, stages.geometryMs, stages.requested, stages.renderBegin));
        });
        listener.Start();
        int[] gcStart = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
        var watch = Stopwatch.StartNew();
        var progress = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        progress.Tick += (_, _) => _status.Text = $"采集中 · {watch.Elapsed.TotalSeconds:F0} / {_options.Seconds} 秒 · UI 已记录 {frames.Count} 次窗口推进";
        _status.Text = "采集中 · 请勿遮挡或缩放窗口"; progress.Start();
        Feed feed;
        try { feed = await Task.Run(() => source.Run(_options.Seconds, ct), ct); }
        finally { progress.Stop(); }
        var collections = gcStart.Select((start, gen) => GC.CollectionCount(gen) - start).ToArray();
        // 给末批一次自然绘制机会。尾段只参与批次覆盖和延迟，不能抬高采集期间的窗口更新率。
        var drain = Stopwatch.StartNew();
        while (lastEnd < feed.Batches[^1].End && drain.ElapsedMilliseconds < 1500) await Task.Delay(10, ct);
        ct.ThrowIfCancellationRequested();
        var result = StressResult.Measure(feed, frames);
        var pixels = frames.Where(f => f.Recorded >= feed.Begin && f.Recorded <= feed.Finish && f.Window.End > feed.Batches[0].Start)
            .Select(f => new { f.PixelWidth, f.PixelHeight }).Distinct().ToArray();
        bool fixed1080p = pixels.Length == 1 && pixels[0].PixelWidth == 1920 && pixels[0].PixelHeight == 1080;
        string geometry = pixels.Length switch { 0 => "没有稳态绘制记录", 1 => $"{pixels[0].PixelWidth}×{pixels[0].PixelHeight}", _ => "尺寸有变化，不能作为固定分辨率基线" };
        using var process = Process.GetCurrentProcess();
        var report = new
        {
            schema = 3, processId = Environment.ProcessId, lowLatencyRequested = _options.LowLatency, fixed1080p, gcCollectionsByGeneration = collections, processLifetimePeakWorkingSetBytes = process.PeakWorkingSet64, measuredUtc = DateTimeOffset.UtcNow, runtime = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription, architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            requestedSeconds = _options.Seconds, channels = ScopeSignal.Channels, targetRate = StressFeed.Rate,
            capacityPerChannel = StressFeed.Capacity, batchSizePerChannel = StressFeed.BatchSize, plotPixels = pixels,
            stopwatchFrequency = Stopwatch.Frequency, displayPresentMeasured = false, result,
            feed, frames = frames.ToArray()
        };
        string output = _options.Output ?? Path.GetFullPath(Path.Combine("artifacts", "live-stress", $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json"));
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        // 只在报告完整落盘后才发布到最终路径；显式指定的既有文件不能覆盖。
        string temp = output + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                await JsonSerializer.SerializeAsync(stream, report, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }, ct);
            File.Move(temp, output);
        }
        finally { File.Delete(temp); }
        static string P95(Distribution? d) => d is null ? "未观测" : $"{d.P95:F1} ms";
        _status.Text = $"{geometry} · 每路 {result.SamplesPerSecondPerChannel / 1e6:F3} MSa/s · UI 更新间隔 P95 {P95(result.UpdateIntervalMs)} · " +
            $"批就绪到进入绘图窗口 P95 {P95(result.ReadyToRecordMs)} · 覆盖 {result.CoveredBatches}/{feed.Batches.Count} 批\n{output}";
        Console.WriteLine(_status.Text);
        if (pixels.Length == 0) throw new InvalidOperationException($"没有稳态绘制记录。原始报告已保存：{output}");
    }
}
