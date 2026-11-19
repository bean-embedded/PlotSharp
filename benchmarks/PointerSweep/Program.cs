using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PlotSharp.Avalonia;
using PlotSharp.Demo;
using PlotSharp.Core;

internal static class Program
{
    // 只投递到基准自己的窗口，不移动系统鼠标，也不向用户正在使用的 Demo 发送事件。
    [DllImport("user32", SetLastError = true)]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows()) { Console.Error.WriteLine("Requires a Windows desktop."); return 1; }
        string? report = null;
        if (args.Length >= 2 && args[^2] == "--report") { report = args[^1]; args = args[..^2]; }
        bool narrowRange = args.Contains("--narrow-range");
        bool batchMarkers = args.Contains("--batch-markers");
        args = args.Where(a => a is not ("--narrow-range" or "--batch-markers")).ToArray();
        bool renderThreadCpu = args.LastOrDefault() == "--render-thread-cpu";
        if (renderThreadCpu) args = args[..^1];
        bool skipReadoutPaint = args.LastOrDefault() == "--skip-readout-paint";
        if (skipReadoutPaint) args = args[..^1];
        bool compositionStages = args.LastOrDefault() == "--composition-stages";
        if (compositionStages) args = args[..^1];
        bool lowLatency = args.LastOrDefault() == "--low-latency";
        if (lowLatency) args = args[..^1];
        int hz = 500;
        string mode = args.Length >= 2 ? args[1] : "overview";
        if (((skipReadoutPaint || renderThreadCpu) && !compositionStages) || (skipReadoutPaint && mode != "live-zoom") ||
            (compositionStages && report is null) ||
            (report is not null && mode == "overview") || args.Length > 2 || mode is not ("overview" or "live-zoom" or "frozen-zoom") ||
            (args.Length >= 1 && (!int.TryParse(args[0], out hz) || hz is not (125 or 250 or 500 or 1000))))
        { Console.Error.WriteLine("Usage: PointerSweep [125|250|500|1000] [overview|live-zoom|frozen-zoom] [--low-latency] [--narrow-range] [--batch-markers] [--composition-stages [--skip-readout-paint] [--render-thread-cpu]] [--report <zoom-report.json>]"); return 1; }
        AppContext.SetSwitch("Avalonia.Diagnostics.Diagnostic.IsEnabled", true);
        return DemoApp.ConfigureDesktop(lowLatency).StartWithClassicDesktopLifetime(args,
            desktop => desktop.Startup += (_, _) =>
            {
                if (desktop.MainWindow is { } window)
                {
                    window.Title = "PlotSharp · 鼠标输入基准（自动关闭）";
                    window.ShowActivated = false;
                }
                Dispatcher.UIThread.Post(() => Run(desktop, hz, mode, report, compositionStages, skipReadoutPaint, renderThreadCpu, batchMarkers, narrowRange));
            });
    }

    private static async void Run(IClassicDesktopStyleApplicationLifetime desktop, int hz, string mode, string? report, bool compositionStages, bool skipReadoutPaint, bool renderThreadCpu, bool batchMarkers, bool narrowRange)
    {
        try
        {
            var window = desktop.MainWindow!;
            await Task.Delay(1500); // 等待首帧、字体和四路实时采集预热。
            var view = window.GetVisualDescendants().OfType<WaveformView>().Single();
            view.BatchSampleMarkers = batchMarkers;
            if (narrowRange) view.SetVerticalRange(-0.1, 0.1);
            var hwnd = window.TryGetPlatformHandle()!.Handle;
            var origin = view.TranslatePoint(default, window)!.Value;
            double scale = window.RenderScaling;
            int x0 = (int)((origin.X + 8) * scale), x1 = (int)((origin.X + view.Bounds.Width - 8) * scale);
            int y = (int)((origin.Y + view.Bounds.Height / 2) * scale);
            if (mode != "overview")
            {
                if (mode == "frozen-zoom") view.Source = ((SynchronizedWaveformBuffer)view.Source!).Freeze();
                // 和用户操作走同一条原生滚轮路径；不能直接 SetWindow，否则会漏测是否退出了实时跟随。
                await WaitUntil(() => view.VisibleWindow.Count == 8192);
                var at = view.PointToScreen(new Point(view.Bounds.Width / 2, view.Bounds.Height / 2));
                if (!PostMessageW(hwnd, 0x020A /* WM_MOUSEWHEEL */, 1200 << 16, (at.Y << 16) | (at.X & 0xffff)))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                await WaitUntil(() => view.VisibleWindow.Count == (int)Math.Round(8192 * Math.Pow(.65, 10)));
                Console.WriteLine($"{mode}: {view.VisibleWindow.Count} visible samples per channel");
            }
            // 仅消融实验：读数仍按原逻辑取点、格式化、写 Text，并占据相同布局空间。
            // 在服务端合成时不画这个视觉，避免把“少收了输入”错当成绘制变快。
            if (skipReadoutPaint)
                window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "CursorReadout").Opacity = 0;
            int moves = 0, readouts = 0, resizes = 0, exits = 0, outside = 0;
            bool injecting = false;
            // 只在诊断模式记录 QPC，提前留出容量，不在鼠标事件或 UI 绘制回调中做 I/O。
            List<long>? moveQpc = report is null ? null : new(8192);
            List<long>? uiRecordQpc = report is null ? null : new(2048);
            List<long>? requestQpc = report is null ? null : new(1024);
            List<long>? renderBeginQpc = report is null ? null : new(1024);
            // PostMessage 不移动系统指针；若真实鼠标在别处，Win32 会给几乎每一条合成移动补发
            // WM_MOUSELEAVE。只在本探针扫过绘图区时滤掉它，否则测到的是反复进出而非连续悬停。
            Win32Properties.AddWndProcHookCallback(window, (nint _, uint msg, nint _, nint _, ref bool handled) =>
            {
                if (injecting && msg == 0x02A3 /* WM_MOUSELEAVE */) handled = true;
                return 0;
            });
            view.PropertyChanged += (_, e) => { if (e.Property == Visual.BoundsProperty) resizes++; };
            view.PointerExited += (_, _) => exits++;
            view.PointerMoved += (_, e) =>
            {
                moves++;
                if (injecting) moveQpc?.Add(Stopwatch.GetTimestamp());
                if (!new Rect(view.Bounds.Size).Contains(e.GetPosition(view))) outside++;
            };
            var cursorGaps = new List<double>(); long cursorTime = 0;
            foreach (var text in window.GetVisualDescendants().OfType<TextBlock>())
                text.PropertyChanged += (_, e) =>
                {
                    if (e.Property != TextBlock.TextProperty || text.Text?.StartsWith('#') != true) return;
                    readouts++;
                    if (cursorTime != 0)
                    {
                        long now = Stopwatch.GetTimestamp();
                        cursorGaps.Add(Stopwatch.GetElapsedTime(cursorTime, now).TotalMilliseconds); cursorTime = now;
                    }
                };

            foreach (bool sweep in mode == "overview" ? new[] { false, true } : new[] { true })
            {
                moves = readouts = resizes = exits = outside = 0;
                var gaps = new List<double>(); long lastEnd = view.VisibleWindow.End, lastTime = Stopwatch.GetTimestamp();
                cursorGaps.Clear(); cursorTime = lastTime;
                // 旁听 Avalonia 的 UI 绘制完成记录，不为测量主动请求动画帧或启动额外轮询。
                var probe = compositionStages ? new CompositionProbe(ElementComposition.GetElementVisual(view)?.Compositor
                    ?? throw new InvalidOperationException("Waveform view is not attached to the compositor"), renderThreadCpu) : null;
                List<double>? geometryMs = report is null ? null : new(1024);
                using var listener = new MeterListener();
                listener.InstrumentPublished = (instrument, l) =>
                {
                    if ((instrument.Meter.Name == "Avalonia.Diagnostic.Meter" &&
                         (instrument.Name == "avalonia.ui.render.time" || (probe is not null && instrument.Name == "avalonia.comp.render.time") ||
                          (renderThreadCpu && instrument.Name == "avalonia.comp.update.time"))) ||
                        (report is not null && instrument.Meter.Name == "PlotSharp.Avalonia" &&
                         instrument.Name is "plotsharp.refresh.request.timestamp" or "plotsharp.render.begin.timestamp" or "plotsharp.geometry.record"))
                        l.EnableMeasurementEvents(instrument);
                };
                listener.SetMeasurementEventCallback<long>((instrument, tick, _, _) =>
                {
                    if (!injecting) return;
                    if (instrument.Name == "plotsharp.refresh.request.timestamp") { requestQpc?.Add(tick); probe?.OnRequest(tick); }
                    else if (instrument.Name == "plotsharp.render.begin.timestamp") renderBeginQpc?.Add(tick);
                });
                listener.SetMeasurementEventCallback<double>((instrument, durationMs, _, _) =>
                {
                    if (instrument.Name == "plotsharp.geometry.record") { if (injecting) geometryMs?.Add(durationMs); return; }
                    if (instrument.Name == "avalonia.comp.update.time") { probe!.OnTargetUpdate(); return; }
                    if (instrument.Name == "avalonia.comp.render.time") { probe!.OnRenderPass(durationMs); return; }
                    // 包含只更新游标的 UI 记录，不限于采集窗口推进；不能用它猜测哪次 Present 含哪一批。
                    if (injecting && uiRecordQpc is not null)
                    {
                        long record = Stopwatch.GetTimestamp();
                        uiRecordQpc.Add(record);
                        probe?.OnUiRecord(record);
                    }
                    if (view.VisibleWindow.End == lastEnd) return;
                    long now = Stopwatch.GetTimestamp();
                    gaps.Add(Stopwatch.GetElapsedTime(lastTime, now).TotalMilliseconds);
                    lastTime = now; lastEnd = view.VisibleWindow.End;
                });
                listener.Start();
                int sent = 0;
                long allocStart = GC.GetAllocatedBytesForCurrentThread();
                long begin = Stopwatch.GetTimestamp();
                injecting = sweep;
                if (sweep) sent = await Task.Run(() => SendSweep(hwnd, x0, x1, y, hz));
                else await Task.Delay(6000);
                long finish = Stopwatch.GetTimestamp();
                long allocated = GC.GetAllocatedBytesForCurrentThread() - allocStart;
                gaps.Add(Stopwatch.GetElapsedTime(lastTime).TotalMilliseconds);
                injecting = false;
                if ((!sweep && (moves != 0 || gaps.Count < 2)) || (sweep && (moves == 0 || exits != 0 || outside != 0)))
                    throw new InvalidOperationException($"Pointer did not follow the scenario: moves={moves}, exits={exits}, outside={outside}");
                if (mode != "overview")
                {
                    if (readouts == 0) throw new InvalidOperationException("No zoomed cursor readout was observed");
                    cursorGaps.Add(Stopwatch.GetElapsedTime(cursorTime).TotalMilliseconds);
                    double firstWaveMs = gaps[0]; cursorGaps.Sort();
                    Console.WriteLine($"waveAdvances={gaps.Count - 1} firstWaveMs={(gaps.Count > 1 ? $"{firstWaveMs:F1}" : "n/a")} cursorP95={cursorGaps[(int)Math.Ceiling(.95 * cursorGaps.Count) - 1]:F1} ms cursorMax={cursorGaps[^1]:F1} ms");
                }
                gaps.Sort();
                if (report is not null)
                {
                    // 仅输出稳态扫动区间；不要把启动、滚轮放大、落盘或关闭窗口的 Present 混进来。
                    // QPC 只能对齐区间，不能给某次鼠标移动认领具体的显示帧。
                    double P95(List<double> sorted) => sorted[(int)Math.Ceiling(.95 * sorted.Count) - 1];
                    File.WriteAllText(report, System.Text.Json.JsonSerializer.Serialize(new {
                        mode, targetHz = hz, processId = Environment.ProcessId, stopwatchFrequency = Stopwatch.Frequency,
                        batchMarkers, narrowRange, geometryMs, uiAllocatedBytes = allocated, renderThreadCpu, skipReadoutPaint, composition = probe?.Snapshot(), measurement = new { begin, finish }, moveQpc, uiRecordQpc, requestQpc, renderBeginQpc, sent, moves, readouts, resizes, samplesPerChannel = view.VisibleWindow.Count,
                        pixelWidth = (int)Math.Ceiling(view.Bounds.Width * scale), pixelHeight = (int)Math.Ceiling(view.Bounds.Height * scale),
                        cursorP95Ms = P95(cursorGaps), waveP95Ms = gaps.Count > 1 ? (double?)P95(gaps) : null
                    }));
                }
                // 冻结画面不前进是正确行为，不能把整段 6 秒误报为卡顿。
                string waveTiming = gaps.Count == 1 ? "waveP95=n/a waveMax=n/a"
                    : $"waveP95={gaps[(int)Math.Ceiling(.95 * gaps.Count) - 1]:F1} ms waveMax={gaps[^1]:F1} ms";
                Console.WriteLine($"{(sweep ? "hover" : "idle"),5} sent={sent} moves={moves} readouts={readouts} resizes={resizes} UI-MiB={allocated / 1048576.0:F2} intervals={gaps.Count} {waveTiming}");
            }
            desktop.Shutdown();
        }
        catch (Exception e) { Console.Error.WriteLine(e); desktop.Shutdown(1); }
    }

    private static async Task WaitUntil(Func<bool> ready)
    {
        var timeout = Stopwatch.StartNew();
        while (!ready())
        {
            if (timeout.ElapsedMilliseconds > 4000) throw new TimeoutException("Expected zoom window was not drawn");
            await Task.Delay(5);
        }
    }

    private static int SendSweep(nint hwnd, int left, int right, int y, int hz)
    {
        int sent = 0; var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 6000)
        {
            long ms = clock.ElapsedMilliseconds;
            int x = left + (int)Math.Abs(ms % 800 - 400) * (right - left) / 400;
            if (!PostMessageW(hwnd, 0x0200 /* WM_MOUSEMOVE */, 0, (y << 16) | (x & 0xffff)))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            sent++;
            // 系统可能合并输入，故另计实际到达控件的 moves，不将请求的频率视作实测频率。
            while (clock.ElapsedMilliseconds < ms + 1000 / hz) Thread.Sleep(1);
        }
        return sent;
    }
}
