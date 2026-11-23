using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PlotSharp.Avalonia.Windows;

namespace PlotSharp.Avalonia;

public sealed partial class PlotView
{
    /// <summary>请求 Windows x64 可等待交换链。默认使用 Avalonia 合成。</summary>
    public static readonly StyledProperty<bool> UseWindowsPresentationProperty =
        AvaloniaProperty.Register<PlotView, bool>(nameof(UseWindowsPresentation));
    /// <summary>启用独占矩形子窗口的低延迟呈现。不支持的宿主自动使用常规绘制。</summary>
    public bool UseWindowsPresentation { get => GetValue(UseWindowsPresentationProperty); set => SetValue(UseWindowsPresentationProperty, value); }
    /// <summary>首帧提交后变为 true，回退或卸载后变为 false。</summary>
    public static readonly DirectProperty<PlotView, bool> IsWindowsPresentationActiveProperty =
        AvaloniaProperty.RegisterDirect<PlotView, bool>(nameof(IsWindowsPresentationActive), p => p.IsWindowsPresentationActive);
    /// <summary>当前是否已经通过 Windows 交换链提交画面。</summary>
    public bool IsWindowsPresentationActive => _windowsActive;
    private bool _windowsActive;
    private PlotSurface? _surface;
    private TopLevel? _presentationRoot;
    private Visual[] _visibilityAncestors = [];

    private void ConfigurePresentation(TopLevel? root)
    {
        RemoveSurface();
        if (!UseWindowsPresentation || !OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            root?.TryGetPlatformHandle()?.HandleDescriptor != "HWND") return;
        _presentationRoot = root;
        root.ScalingChanged += ScaleChanged;
        _visibilityAncestors = this.GetVisualAncestors().ToArray();
        foreach (var ancestor in _visibilityAncestors) ancestor.PropertyChanged += AncestorChanged;
        _surface = new(this) { IsHitTestVisible = false, Focusable = false };
        VisualChildren.Insert(0, _surface);
        InvalidateMeasure();
    }

    private void ScaleChanged(object? sender, EventArgs args) => RequestPlotFrame();

    private void AncestorChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        // 标签页隐藏时写入通知会被合并，恢复显示必须主动唤醒最后一批。
        if (change.Property == IsVisibleProperty && change.NewValue is true)
            Dispatcher.UIThread.Post(RequestPlotFrame, DispatcherPriority.Render);
    }

    private void RemoveSurface()
    {
        if (_presentationRoot != null) _presentationRoot.ScalingChanged -= ScaleChanged;
        _presentationRoot = null;
        foreach (var ancestor in _visibilityAncestors) ancestor.PropertyChanged -= AncestorChanged;
        _visibilityAncestors = [];
        if (_surface is not { } old) return;
        _surface = null;
        old.Stop();
        VisualChildren.Remove(old);
        SetAndRaise(IsWindowsPresentationActiveProperty, ref _windowsActive, false);
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void RequestPlotFrame()
    {
        if (_surface is { } surface) surface.Request();
        else InvalidateVisual();
    }

    internal void DidPresent(PlotSurface surface)
    {
        if (_surface == surface) SetAndRaise(IsWindowsPresentationActiveProperty, ref _windowsActive, true);
    }

    internal void PresentationFailed(PlotSurface surface, Exception error)
    {
        Trace.TraceWarning("PlotSharp Windows presentation: {0}", error);
        Dispatcher.UIThread.Post(() => { if (_surface == surface) RemoveSurface(); });
    }

    internal void PrepareWindowsFrame()
    {
        _streamRefresh?.BeginRender();
        UpdateFollow();
        _cursorOverlay?.ReadCurrent();
    }

    internal void DrawWindowsFrame(DrawingContext context)
    {
        DrawPlot(context);
        _selectionBand?.DrawBand(context);
        DrawSampleCursor(context);
    }
}
