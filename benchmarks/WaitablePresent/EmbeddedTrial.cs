using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;

namespace PlotSharp.WaitablePresent;

[SupportedOSPlatform("windows")]
internal sealed class EmbeddedTrial : Application
{
    private static Action<nint, Native.Point, CancellationToken> _measure = null!;
    private static FramePointer? _pointer;

    internal static int Start(string[] args, Action<nint, Native.Point, CancellationToken> measure, FramePointer? pointer)
    {
        _measure = measure;
        _pointer = pointer;
        try { return AppBuilder.Configure<EmbeddedTrial>().UsePlatformDetect().StartWithClassicDesktopLifetime(args); }
        finally { _pointer = null; _measure = null!; }
    }

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var host = new Child();
            var window = new Window { Title = "PlotSharp · 嵌入式实时曲线", Content = host, CanResize = false,
                Topmost = true, Width = 1100, Height = 720, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            var stop = new CancellationTokenSource();
            bool finished = false;
            window.Closing += (_, e) =>
            {
                if (finished) return;
                // 先结束工作线程并释放交换链，随后才允许 Avalonia 销毁子 HWND。
                e.Cancel = true;
                stop.Cancel();
            };
            window.Opened += async (_, _) =>
            {
                int exit = 0;
                try
                {
                    var screen = window.Screens.ScreenFromWindow(window) ?? throw new InvalidOperationException("No display");
                    window.Width = 2010 / window.RenderScaling;
                    window.Height = 1158 / window.RenderScaling;
                    window.Position = new(screen.WorkingArea.X + (screen.WorkingArea.Width - 2010) / 2,
                        screen.WorkingArea.Y + (screen.WorkingArea.Height - 1158) / 2);
                    var clock = Stopwatch.StartNew();
                    Native.Point origin;
                    while (Native.child_geometry(host.Handle, out origin, out int w, out int h) == 0 || w != 2010 || h != 1158)
                    {
                        if (clock.Elapsed.TotalSeconds > 8) throw new TimeoutException($"Unexpected child size {w} x {h}");
                        await Task.Delay(20, stop.Token);
                    }
                    nint handle = host.Handle;
                    if (_pointer != null) Native.window_set_pointer(handle, _pointer.Sink);
                    await Task.Run(() => _measure(handle, origin, stop.Token));
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    exit = desktop.Args is ["--preview"] ? 0 : 1;
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); exit = 1; }
                finally { finished = true; stop.Dispose(); desktop.Shutdown(exit); }
            };
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }

    private sealed class Child : NativeControlHost
    {
        internal nint Handle { get; private set; }
        protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
        {
            Handle = Native.child_open(parent.Handle);
            if (Handle == 0) throw new InvalidOperationException("Cannot create D3D child window");
            return new PlatformHandle(Handle, "HWND");
        }
        protected override void DestroyNativeControlCore(IPlatformHandle control)
        {
            Native.child_close(control.Handle);
            Handle = 0;
        }
    }
}
