using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Win32.SafeHandles;

namespace PlotSharp.Avalonia.Windows;

// 槽位等待由线程池完成。源、视口和 Avalonia 对象始终在 UI 线程读取。
internal sealed class PlotSurface(PlotView owner) : NativeControlHost
{
    private sealed class Frame(PlotView owner) : Control
    {
        internal double Scale { get; set; }
        public override void Render(DrawingContext context)
        {
            using var transform = context.PushTransform(Matrix.CreateScale(Scale, Scale));
            owner.DrawWindowsFrame(context);
        }
    }

    private readonly Frame _frame = new(owner);
    private nint _window, _presenter;
    private GpuTarget? _gpu;
    private sealed class FrameSlot : WaitHandle
    {
        internal FrameSlot(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }
    private FrameSlot? _slot;
    private RegisteredWaitHandle? _wait;
    private PixelSize _size;
    private bool _queued, _failed;
    private long _lastBatch;

    internal void RequestBatch()
    {
        _lastBatch = Stopwatch.GetTimestamp();
        Request();
    }
    private DispatcherTimer? _pointerTimer;

    internal void RequestPointer(bool followsStream)
    {
        if (_queued || _failed) return;
        if (!followsStream) { Request(); return; }
        // 移动读数线与下一批曲线在同一帧提交。采集停止时定时器仍能送出最后一次输入。
        if (_pointerTimer == null)
        {
            _pointerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(22) };
            _pointerTimer.Tick += (_, _) => { _pointerTimer.Stop(); Request(); };
        }
        if (!_pointerTimer.IsEnabled) _pointerTimer.Start();
    }
    private int _generation;

    [DllImport("PlotSharp.Windows")] private static extern int plot_open(nint hwnd, int width, int height, out nint presenter,
        out nint device, out nint texture, out SafeWaitHandle slot);
    [DllImport("PlotSharp.Windows")] private static extern int plot_submit(nint presenter);
    [DllImport("PlotSharp.Windows")] private static extern void plot_close(nint presenter);
    [DllImport("PlotSharp.Windows")] private static extern bool plot_pass_input(nint child, nint holder, nint root);

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var handle = base.CreateNativeControlCore(parent);
        _window = handle.Handle;
        try
        {
            if (!plot_pass_input(_window, parent.Handle, TopLevel.GetTopLevel(owner)?.TryGetPlatformHandle()?.Handle ?? 0)) throw new InvalidOperationException("Cannot configure native hit testing");
        }
        catch (Exception ex) when (IsBackendFailure(ex)) { Fail(ex); }
        Request();
        return handle;
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        Stop();
        _window = 0;
        base.DestroyNativeControlCore(control);
    }

    internal void Stop()
    {
        _pointerTimer?.Stop();
        ++_generation;
        _queued = false;
        _wait?.Unregister(null);
        _wait = null;
        _slot?.Dispose();
        _slot = null;
        _gpu?.Dispose();
        _gpu = null;
        if (_presenter != 0) { plot_close(_presenter); _presenter = 0; }
    }

    internal void Request()
    {
        if (_window == 0 || _queued || _failed || !IsEffectivelyVisible) return;
        _pointerTimer?.Stop();
        _queued = true;
        int generation = _generation;
        Dispatcher.UIThread.Post(() => { if (_generation == generation) Prepare(); }, DispatcherPriority.Render);
    }

    private void Prepare()
    {
        try
        {
            double scale = TopLevel.GetTopLevel(owner)?.RenderScaling ?? 1;
            var size = PixelSize.FromSize(owner.Bounds.Size, scale);
            if (size.Width < 1 || size.Height < 1 || !IsEffectivelyVisible) { _queued = false; return; }
            if (_size != size || _gpu == null)
            {
                Stop();
                _queued = true;
                Marshal.ThrowExceptionForHR(plot_open(_window, size.Width, size.Height, out _presenter, out var device, out var texture, out var handle));
                _slot = new FrameSlot(handle);
                _gpu = new(device, texture, size.Width, size.Height);
                _size = size;
            }
            int generation = _generation;
            if (_slot!.WaitOne(0)) Draw(generation, false);
            else _wait = ThreadPool.RegisterWaitForSingleObject(_slot, (_, timedOut) =>
                Dispatcher.UIThread.Post(() => Draw(generation, timedOut), DispatcherPriority.Render), null, 2000, true);
        }
        catch (Exception ex) when (IsBackendFailure(ex)) { Fail(ex); }
    }

    private void Draw(int generation, bool timedOut)
    {
        if (_generation != generation) return;
        _wait?.Unregister(null);
        _wait = null;
        if (timedOut) { Fail(new TimeoutException("DXGI frame latency wait")); return; }
        try
        {
            var bounds = new Rect(owner.Bounds.Size);
            var scale = TopLevel.GetTopLevel(owner)?.RenderScaling ?? 1;
            if (PixelSize.FromSize(bounds.Size, scale) != _size) { _queued = false; Request(); return; }
            _frame.Scale = scale;
            var pixels = new Size(_size.Width, _size.Height);
            _frame.Measure(pixels);
            _frame.Arrange(new Rect(pixels));
            owner.PrepareWindowsFrame();
            if (generation != _generation) return;
            _gpu!.Draw(_frame);
            Marshal.ThrowExceptionForHR(plot_submit(_presenter));
            owner.DidPresent(this);
        }
        catch (Exception ex) when (IsBackendFailure(ex)) { Fail(ex); }
        finally
        {
            if (generation == _generation)
            {
                _queued = false;
                // 活跃采集时提前等待下一槽位。写入停下后最多再走 80 ms，静态图不空转。
                if (owner.IsFollowing && _lastBatch != 0 && Stopwatch.GetElapsedTime(_lastBatch).TotalMilliseconds < 80) Request();
            }
        }
    }

    private static bool IsBackendFailure(Exception ex) => ex is DllNotFoundException or EntryPointNotFoundException or
        BadImageFormatException or ExternalException or InvalidOperationException or NotSupportedException;

    private void Fail(Exception ex)
    {
        _failed = true;
        Stop();
        owner.PresentationFailed(this, ex);
    }
}
