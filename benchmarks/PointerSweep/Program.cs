using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PlotSharp.Avalonia;
using PlotSharp.Demo;

internal static class Program
{
    // 只投递到基准自己的窗口，不移动系统鼠标，也不向用户正在使用的 Demo 发送事件。
    [DllImport("user32", SetLastError = true)]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows()) { Console.Error.WriteLine("Requires a Windows desktop."); return 1; }
        int hz = 500;
        if (args.Length > 1 || (args.Length == 1 && (!int.TryParse(args[0], out hz) || hz is not (125 or 250 or 500 or 1000))))
        { Console.Error.WriteLine("Usage: PointerSweep [125|250|500|1000]"); return 1; }
        AppContext.SetSwitch("Avalonia.Diagnostics.Diagnostic.IsEnabled", true);
        return AppBuilder.Configure<DemoApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args,
            desktop => desktop.Startup += (_, _) =>
            {
                if (desktop.MainWindow is { } window)
                {
                    window.Title = "PlotSharp · 鼠标输入基准（自动关闭）";
                    window.ShowActivated = false;
                }
                Dispatcher.UIThread.Post(() => Run(desktop, hz));
            });
    }

    private static async void Run(IClassicDesktopStyleApplicationLifetime desktop, int hz)
    {
        try
        {
            var window = desktop.MainWindow!;
            await Task.Delay(1500); // 等待首帧、字体和四路实时采集预热。
            var view = window.GetVisualDescendants().OfType<WaveformView>().Single();
            var hwnd = window.TryGetPlatformHandle()!.Handle;
            var origin = view.TranslatePoint(default, window)!.Value;
            double scale = window.RenderScaling;
            int x0 = (int)((origin.X + 8) * scale), x1 = (int)((origin.X + view.Bounds.Width - 8) * scale);
            int y = (int)((origin.Y + view.Bounds.Height / 2) * scale);
            int moves = 0, readouts = 0, resizes = 0, exits = 0, outside = 0;
            bool injecting = false;
            // PostMessage 不移动系统指针；若真实鼠标在别处，Win32 会给几乎每一条合成移动补发
            // WM_MOUSELEAVE。只在本探针扫过绘图区时滤掉它，否则测到的是反复进出而非连续悬停。
            Win32Properties.AddWndProcHookCallback(window, (nint _, uint msg, nint _, nint _, ref bool handled) =>
            {
                if (injecting && msg == 0x02A3 /* WM_MOUSELEAVE */) handled = true;
                return 0;
            });
            view.PropertyChanged += (_, e) => { if (e.Property == Visual.BoundsProperty) resizes++; };
            view.PointerExited += (_, _) => exits++;
            view.PointerMoved += (_, e) => { moves++; if (!new Rect(view.Bounds.Size).Contains(e.GetPosition(view))) outside++; };
            foreach (var text in window.GetVisualDescendants().OfType<TextBlock>())
                text.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty && text.Text?.StartsWith('#') == true) readouts++; };

            foreach (bool sweep in new[] { false, true })
            {
                moves = readouts = resizes = exits = outside = 0;
                var gaps = new List<double>(); long lastEnd = view.VisibleWindow.End, lastTime = Stopwatch.GetTimestamp();
                // 旁听 Avalonia 的 UI 绘制完成记录，不为测量主动请求动画帧或启动额外轮询。
                using var listener = new MeterListener();
                listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == "Avalonia.Diagnostic.Meter" && instrument.Name == "avalonia.ui.render.time")
                        l.EnableMeasurementEvents(instrument);
                };
                listener.SetMeasurementEventCallback<double>((_, _, _, _) =>
                {
                    if (view.VisibleWindow.End == lastEnd) return;
                    long now = Stopwatch.GetTimestamp();
                    gaps.Add(Stopwatch.GetElapsedTime(lastTime, now).TotalMilliseconds);
                    lastTime = now; lastEnd = view.VisibleWindow.End;
                });
                listener.Start();
                int sent = 0;
                long allocStart = GC.GetAllocatedBytesForCurrentThread();
                injecting = sweep;
                if (sweep) sent = await Task.Run(() => SendSweep(hwnd, x0, x1, y, hz));
                else await Task.Delay(6000);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - allocStart;
                gaps.Add(Stopwatch.GetElapsedTime(lastTime).TotalMilliseconds);
                injecting = false;
                if ((!sweep && (moves != 0 || gaps.Count < 2)) || (sweep && (moves == 0 || exits != 0 || outside != 0)))
                    throw new InvalidOperationException($"Pointer did not follow the scenario: moves={moves}, exits={exits}, outside={outside}");
                gaps.Sort();
                Console.WriteLine($"{(sweep ? "hover" : "idle"),5} sent={sent} moves={moves} readouts={readouts} resizes={resizes} UI-MiB={allocated / 1048576.0:F2} intervals={gaps.Count} p95={gaps[(int)Math.Ceiling(.95 * gaps.Count) - 1]:F1} ms max={gaps[^1]:F1} ms");
            }
            desktop.Shutdown();
        }
        catch (Exception e) { Console.Error.WriteLine(e); desktop.Shutdown(1); }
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
