using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PlotSharp.Core;

namespace PlotSharp.Avalonia;

/// <summary>单通道等间隔波形控件。Source 可在 XAML 中绑定；视口操作在 UI 线程执行，采集线程只写数据源。</summary>
public sealed class WaveformView : Control
{
    public static readonly StyledProperty<IWaveformSource?> SourceProperty =
        AvaloniaProperty.Register<WaveformView, IWaveformSource?>(nameof(Source));
    public IWaveformSource? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    private static readonly IBrush BackgroundBrush = Brush.Parse("#10191F"), TraceBrush = Brush.Parse("#FFCF63");
    private static readonly Pen Grid = new(Brush.Parse("#25343D")), Axis = new(Brush.Parse("#42555E")),
        Trigger = new(Brush.Parse("#72C9B4"), 1, DashStyle.Dash);
    private readonly List<TracePoint> _points = new(4096);
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private int _count = 8192;
    private long? _left;
    private long _renderedEnd = -1;
    private double? _dragX;
    private long _dragStart;
    private double _yMin = -1, _yMax = 2;
    private Pen _tracePen = new(TraceBrush);
    public SampleWindow VisibleWindow { get; private set; }

    public WaveformView()
    {
        ClipToBounds = true;
        // 定时检查有没有新样本，而不是每次 Append 都投递 UI 事件。一帧可显示多批数据。
        _refresh.Tick += (_, _) =>
        {
            if (Source is { } s && s.Available.End != _renderedEnd) InvalidateVisual();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    { base.OnAttachedToVisualTree(e); _refresh.Start(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    { _refresh.Stop(); base.OnDetachedFromVisualTree(e); }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
        { _renderedEnd = -1; VisibleWindow = default; _left = null; InvalidateVisual(); }
    }

    /// <summary>按样本数设置横向视口。start 为 null 时跟随尾部；给定序号只是定位历史，并不会冻结数据。</summary>
    public void SetWindow(long? start, int samples)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(samples);
        _left = start; _count = samples; InvalidateVisual();
    }

    public void SetVerticalRange(double min, double max)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max) || !double.IsFinite(max - min) || min >= max)
            throw new ArgumentOutOfRangeException(nameof(max));
        _yMin = min; _yMax = max; InvalidateVisual();
    }

    /// <summary>把控件内的横坐标还原为最近的原始样本，不对全览折线插值。数据被覆盖或遇到缺口时返回 false。</summary>
    public bool TryReadAt(double localX, out long index, out float value)
    {
        var window = VisibleWindow;
        index = window.Start + (long)Math.Round(Fraction(localX) * Math.Max(0, window.Count - 1));
        value = default;
        return window.Count > 0 && Source is { } s && s.TryRead(index, out value) && float.IsFinite(value);
    }

    private double Fraction(double x) => Math.Clamp(x / Math.Max(1, Bounds.Width), 0, 1);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var size = Bounds.Size;
        context.DrawRectangle(BackgroundBrush, null, new Rect(size));
        if (size.Width < 1 || size.Height < 1) return;
        for (int i = 1; i < 10; i++)
        { var x = size.Width * i / 10; context.DrawLine(Grid, new(x, 0), new(x, size.Height)); }
        for (int i = 1; i < 6; i++)
        { var y = size.Height * i / 6; context.DrawLine(Grid, new(0, y), new(size.Width, y)); }
        double Y(double value) => (_yMax - value) / (_yMax - _yMin) * size.Height;
        if (_yMin < 0 && _yMax > 0) context.DrawLine(Axis, new(0, Y(0)), new(size.Width, Y(0)));
        if (Source is not { } source) return;
        // Bounds 使用逻辑像素，选点需要物理像素列数。200% 缩放时，100 个逻辑像素对应 200 列。
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var width = Math.Max(1, (int)Math.Ceiling(size.Width * scale));
        // 先记录尾序号再查询：若两步之间发生写入，下次检查至多多画一帧。
        // 若在查询之后才记序号，就可能把刚写入但尚未画出的数据误认为已经显示。
        _renderedEnd = source.Available.End;
        var w = VisibleWindow = source.Project(_left, _count, width, _points);
        if (w.Count == 0) return;
        double X(long i) => (i - w.Start) * size.Width / Math.Max(1, w.Count - 1);
        if (source is FrozenWaveform { TriggerIndex: long edge } && edge >= w.Start && edge < w.End)
            context.DrawLine(Trigger, new(X(edge), 0), new(X(edge), size.Height));
        if (_tracePen.Thickness != 1 / scale) _tracePen = new Pen(TraceBrush, 1 / scale);
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            for (int i = 0; i < _points.Count; i++)
            {
                var p = _points[i]; var xy = new Point(X(p.Index), Y(p.Value));
                if (p.StartsSegment) path.BeginFigure(xy, false); else path.LineTo(xy);
                bool end = i + 1 == _points.Count || _points[i + 1].StartsSegment;
                if (end) path.EndFigure(false);
                // 放大到能分辨样本时画点；只有一个点的孤立段也要画点，否则它没有线段可见。
                if (w.Count <= width / 7 || (p.StartsSegment && end))
                    context.DrawEllipse(TraceBrush, null, xy, 2, 2);
            }
        }
        context.DrawGeometry(null, _tracePen, geometry);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var w = VisibleWindow;
        if (w.Count == 0 || Source is not { } s || e.Delta.Y == 0) return;
        int count = (int)Math.Clamp(Math.Round(w.Count * Math.Pow(0.65, e.Delta.Y)), 1, Math.Max(1, s.Available.Count));
        // 鼠标距左端的比例为 f。新左端平移 f × (旧点数 − 新点数)，让光标尽量留在同一个样本上。
        SetWindow(w.Start + (long)Math.Round(Fraction(e.GetPosition(this).X) * (w.Count - count)), count);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || VisibleWindow.Count == 0) return;
        _dragX = e.GetPosition(this).X; _dragStart = VisibleWindow.Start;
        e.Pointer.Capture(this); e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragX is double x) SetWindow(_dragStart + (long)Math.Round((x - e.GetPosition(this).X)
            * Math.Max(1, VisibleWindow.Count - 1) / Math.Max(1, Bounds.Width)), _count);
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragX.HasValue) { _dragX = null; e.Pointer.Capture(null); }
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    { _dragX = null; base.OnPointerCaptureLost(e); }
}
