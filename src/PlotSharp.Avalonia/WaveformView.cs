using System.Diagnostics;
using System.Diagnostics.Metrics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PlotSharp.Core;

namespace PlotSharp.Avalonia;

/// <summary>共享时间轴的等间隔波形控件。Source 可在 XAML 中绑定；视口操作在 UI 线程执行，采集线程只写数据源。</summary>
public sealed partial class WaveformView : Control
{
    /// <summary><see cref="Source"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<IWaveformSource?> SourceProperty =
        AvaloniaProperty.Register<WaveformView, IWaveformSource?>(nameof(Source));
    /// <summary>用于绘制、读数和跟随的等间隔采样源。</summary>
    public IWaveformSource? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    /// <summary>跟随尾部时，滚轮只改变时基，不定位历史。实时监视可启用；快照回看应关闭以保留鼠标锚点。</summary>
    public bool KeepFollowingOnWheelZoom { get; set; }

    /// <summary><see cref="ShowGrid"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<bool> ShowGridProperty =
        AvaloniaProperty.Register<WaveformView, bool>(nameof(ShowGrid), true);
    /// <summary>显示横纵轴参考网格。</summary>
    public bool ShowGrid { get => GetValue(ShowGridProperty); set => SetValue(ShowGridProperty, value); }
    /// <summary><see cref="BatchSampleMarkers"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<bool> BatchSampleMarkersProperty =
        AvaloniaProperty.Register<WaveformView, bool>(nameof(BatchSampleMarkers));
    /// <summary>放大时将分开的采样圆点按通道合并提交。可缩短某些设备的起步尖峰，但日常帧不一定更快，默认关闭。</summary>
    public bool BatchSampleMarkers { get => GetValue(BatchSampleMarkersProperty); set => SetValue(BatchSampleMarkersProperty, value); }
    /// <summary><see cref="LiveTriggerLevel"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<float?> LiveTriggerLevelProperty =
        AvaloniaProperty.Register<WaveformView, float?>(nameof(LiveTriggerLevel));
    /// <summary>实时源的触发电平参考线；null 表示隐藏。内置快照显示捕获时的电平，与当前设置无关。</summary>
    public float? LiveTriggerLevel { get => GetValue(LiveTriggerLevelProperty); set => SetValue(LiveTriggerLevelProperty, value); }
    /// <summary><see cref="LiveTriggerChannel"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<int> LiveTriggerChannelProperty =
        AvaloniaProperty.Register<WaveformView, int>(nameof(LiveTriggerChannel));
    /// <summary>实时触发电平使用哪一路的显示刻度，从 0 起。仅影响标线，不改变采集端设置。</summary>
    public int LiveTriggerChannel { get => GetValue(LiveTriggerChannelProperty); set => SetValue(LiveTriggerChannelProperty, value); }
    static WaveformView() => AffectsRender<WaveformView>(ShowGridProperty, ShowChannelZeroMarkersProperty,
        BatchSampleMarkersProperty, LiveTriggerLevelProperty, LiveTriggerChannelProperty);

    private static readonly Meter Meter = new("PlotSharp.Avalonia");
    // 时间线探针只在有监听器时读 Stopwatch；两个时间戳都取在 UI 线程，单位是 Stopwatch 原始 tick。
    private static readonly Histogram<long> DataRedraw = Meter.CreateHistogram<long>("plotsharp.refresh.request.timestamp", "ticks");
    private static readonly Histogram<long> RenderBegin = Meter.CreateHistogram<long>("plotsharp.render.begin.timestamp", "ticks");
    private static readonly Histogram<double> GeometryTime = Meter.CreateHistogram<double>("plotsharp.geometry.record", "ms");
    private static readonly IBrush BackgroundBrush = Brush.Parse("#10191F");
    private static readonly IBrush[] Palette = [Brush.Parse("#FFCF63"), Brush.Parse("#60DACE"), Brush.Parse("#DF95E8"), Brush.Parse("#7BA9FF")];
    /// <summary>返回零基通道下标对应的默认画刷。</summary>
    public static IBrush ChannelBrush(int channel)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(channel);
        return Palette[channel % Palette.Length];
    }
    private static readonly Pen Grid = new(Brush.Parse("#25343D")), Axis = new(Brush.Parse("#42555E")),
        Trigger = new(Brush.Parse("#72C9B4"), 1, DashStyle.Dash);
    private FormattedText? _triggerLabel;
    private List<TracePoint>[] _traces = [];
    private List<TracePoint>?[] _visible = [];
    private RedrawSubscription? _subscription;
    private bool _attached;
    // 仅为不支持批次通知的外部数据源保留原有轮询。内置实时源按批唤醒，内置快照无需计时器。
    private readonly DispatcherTimer _refresh = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private int _count = 8192;
    private long? _left;
    private long _renderedEnd = -1;
    private IPointer? _dragPointer;
    private double? _dragX;
    private long _dragStart;
    private double _yMin = -1, _yMax = 2;
    private Pen[] _pens = [];
    private double _penScale;
    /// <summary>当前绘制的绝对样本区间。</summary>
    public SampleWindow VisibleWindow { get; private set; }

    /// <summary>创建等间隔采样与示波器回看控件。</summary>
    public WaveformView()
    {
        ClipToBounds = true;
        // 即使走兼容路径，也只在数据发生变化时请求绘制。
        _refresh.Tick += (_, _) =>
        {
            if (Source is { } s && s.Available.End != _renderedEnd) RequestDataRedraw();
        };
    }

    private void RequestDataRedraw()
    {
        if (DataRedraw.Enabled) DataRedraw.Record(Stopwatch.GetTimestamp());
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    { base.OnAttachedToVisualTree(e); _attached = true; ConfigureRefresh(); }
    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    { _attached = false; ConfigureRefresh(); base.OnDetachedFromVisualTree(e); }

    private void ConfigureRefresh()
    {
        _refresh.Stop();
        _subscription?.Dispose();
        _subscription = null;
        if (!_attached) return;
        if (Source is IWaveformUpdateSource live)
            _subscription = new(live, static action => Dispatcher.UIThread.Post(action, DispatcherPriority.Render), RequestDataRedraw);
        else if (Source is not (null or FrozenWaveform or FrozenWaveformGroup)) _refresh.Start();
    }

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
        {
            int channels = Source is WaveformGroup g ? g.ChannelCount : Source is null ? 0 : 1;
            // 从实时数据切换成同通道数的快照时，保留用户的显示开关、垂直刻度与输出缓冲。
            if (_traces.Length != channels)
            {
                _traces = Enumerable.Range(0, channels).Select(_ => new List<TracePoint>(4096)).ToArray();
                _visible = [.. _traces];
                _channelScales = new ChannelScale?[channels];
                _zeroLabels = new FormattedText?[channels];
            }
            ResetMeasurement();
            ConfigureRefresh();
            _renderedEnd = -1; VisibleWindow = default; _left = null; InvalidateVisual();
        }
        else if (change.Property == IsCursorMeasurementEnabledProperty && !IsCursorMeasurementEnabled) ResetMeasurement();
    }

    /// <summary>按样本数设置横向视口。start 为 null 时跟随尾部；给定序号只是定位历史，并不会冻结数据。</summary>
    public void SetWindow(long? start, int samples)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(samples);
        _left = start; _count = samples; InvalidateVisual();
    }

    /// <summary>只控制显示，不停采该路，也不改变触发源；成组数据会直接跳过隐藏通道的选点。</summary>
    public void SetChannelVisible(int channel, bool visible)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(channel);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(channel, _visible.Length);
        _visible[channel] = visible ? _traces[channel] : null;
        InvalidateVisual();
    }

    /// <summary>查询零基通道的显示状态。</summary>
    public bool IsChannelVisible(int channel) => _visible[channel] is not null;

    /// <summary>在同一个采样序号上读取所有通道。非有限值表示该路缺口，其他通道读数仍然有效。</summary>
    public bool TryReadFrameAt(double localX, Span<float> values, out long index)
    {
        index = IndexAt(localX);
        if (VisibleWindow.Count == 0 || Source is not { } s) return false;
        if (s is WaveformGroup group) return group.TryReadFrame(index, values);
        if (values.IsEmpty) throw new ArgumentException("One value is required.", nameof(values));
        return s.TryRead(index, out values[0]);
    }

    /// <summary>设置未启用独立刻度的通道所用的公共纵轴范围。</summary>
    public void SetVerticalRange(double min, double max)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max) || !double.IsFinite(max - min) || min >= max)
            throw new ArgumentOutOfRangeException(nameof(max));
        _yMin = min; _yMax = max; InvalidateVisual();
    }

    /// <summary>把控件内的横坐标还原为最近的原始样本，不对全览折线插值。数据被覆盖或遇到缺口时返回 false。</summary>
    public bool TryReadAt(double localX, out long index, out float value)
    {
        index = IndexAt(localX);
        value = default;
        return VisibleWindow.Count > 0 && Source is { } s && s.TryRead(index, out value) && float.IsFinite(value);
    }

    private long IndexAt(double x) => VisibleWindow.Start + (long)Math.Round(Fraction(x) * Math.Max(0, VisibleWindow.Count - 1));
    private double Fraction(double x) => Math.Clamp(x / Math.Max(1, Bounds.Width), 0, 1);

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        _subscription?.BeginRender();
        if (RenderBegin.Enabled) RenderBegin.Record(Stopwatch.GetTimestamp());
        base.Render(context);
        var size = Bounds.Size;
        context.DrawRectangle(BackgroundBrush, null, new Rect(size));
        if (size.Width < 1 || size.Height < 1) return;
        bool showChannelZeros = ShowChannelZeroMarkers;
        if (ShowGrid)
        {
            for (int i = 1; i < HorizontalDivisions; i++)
            { var x = size.Width * i / HorizontalDivisions; context.DrawLine(Grid, new(x, 0), new(x, size.Height)); }
            for (int i = 1; i < VerticalDivisions; i++)
            { var y = size.Height * i / VerticalDivisions; context.DrawLine(Grid, new(0, y), new(size.Width, y)); }
            // 公共零线只适用于共用纵轴的可见通道；示波器模式则始终逐通道标零。
            if (!showChannelZeros && _yMin < 0 && _yMax > 0 && !HasVisibleIndependentScale())
            {
                double zero = new VerticalMap(_yMin, _yMax).Y(0, size.Height);
                context.DrawLine(Axis, new(0, zero), new(size.Width, zero));
            }
        }
        if (Source is not { } source) return;
        // Bounds 使用逻辑像素，选点需要物理像素列数。200% 缩放时，100 个逻辑像素对应 200 列。
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var width = Math.Max(1, (int)Math.Ceiling(size.Width * scale));
        // 先记录尾序号再查询：若两步之间发生写入，下次检查至多多画一帧。
        // 若在查询之后才记序号，就可能把刚写入但尚未画出的数据误认为已经显示。
        if (_refresh.IsEnabled) _renderedEnd = source.Available.End;
        var w = VisibleWindow = source is WaveformGroup group
            ? group.ProjectChannels(_left, _count, width, _visible)
            : source.Project(_left, _count, width, _traces[0]);
        if (w.Count == 0) return;
        DrawTriggerGuides(context, source, w, size);
        if (scale != _penScale)
        {
            _penScale = scale;
            _pens = Array.ConvertAll(Palette, brush => new Pen(brush, 1 / scale));
        }
        bool measureGeometry = GeometryTime.Enabled;
        long begin = measureGeometry ? Stopwatch.GetTimestamp() : 0;
        for (int c = 0; c < _visible.Length; c++)
            if (_visible[c] is { } points && points.Count != 0)
                DrawChannel(context, points, _pens[c % _pens.Length], w, width, size, MapFor(c));
        if (measureGeometry) GeometryTime.Record(Stopwatch.GetElapsedTime(begin).TotalMilliseconds);
        if (showChannelZeros) DrawChannelZeros(context, size);
        if (Cursors != default) DrawCursors(context);
    }

    private void DrawTriggerGuides(DrawingContext context, IWaveformSource source, SampleWindow window, Size size)
    {
        // 实时线仅预览设置；单次捕获只认自身的阈值，手动冻结不应沿用下一次的触发设置。
        (long? index, float? level, int channel) = source switch
        {
            FrozenWaveform f => (f.TriggerIndex, f.TriggerSettings?.Level, 0),
            FrozenWaveformGroup g => (g.TriggerIndex, g.TriggerSettings?.Level, g.TriggerChannel ?? 0),
            _ => (null, LiveTriggerLevel, LiveTriggerChannel)
        };
        if (index is long edge && edge >= window.Start && edge < window.End)
        {
            double x = (edge - window.Start) * size.Width / Math.Max(1, window.Count - 1);
            context.DrawLine(Trigger, new(x, 0), new(x, size.Height));
        }
        // 超出纵轴时不把线吸到屏幕边缘，以免把边界电压误读成阈值。
        if (level is not float v || (uint)channel >= (uint)_channelScales.Length) return;
        var map = MapFor(channel);
        if (!(v >= map.Min && v <= map.Max)) return;
        double y = map.Y(v, size.Height);
        const double tagSize = 16;
        var tag = new Rect(Math.Max(0, size.Width - tagSize), Math.Clamp(y - tagSize / 2, 0, Math.Max(0, size.Height - tagSize)),
            tagSize, tagSize);
        context.DrawLine(Trigger, new(0, y), new(tag.X, y));
        context.DrawRectangle(Trigger.Brush, null, tag);
        var label = _triggerLabel ??= Label("T");
        context.DrawText(label, new(tag.Center.X - label.Width / 2, tag.Center.Y - label.Height / 2));
    }

    private void DrawChannel(DrawingContext context, List<TracePoint> points, Pen pen, SampleWindow w, int width, Size size, VerticalMap map)
    {
        const double radius = 2;
        bool showMarkers = w.Count <= width / 7;
        bool clip = ClipToBounds;
        // 稀疏放大图：如果整路严格在同一侧，连线也不可能穿过绘图区。先看首点，正常在屏内则不扫描。
        // 给圆、尖角描边和抗锯齿留余量。用户关闭控件裁切时不能剔除视口外的内容。
        double margin = Math.Max(radius, pen.Thickness * pen.MiterLimit) + pen.Thickness;
        double Y(float value) => map.Y(value, size.Height);
        if (clip && showMarkers)
        {
            double firstY = Y(points[0].Value);
            if (firstY < -margin || firstY > size.Height + margin)
            {
                bool above = firstY < -margin;
                int i = 1;
                for (; i < points.Count; i++)
                {
                    double y = Y(points[i].Value);
                    if (!(above ? y < -margin : y > size.Height + margin)) break;
                }
                if (i == points.Count) return;
            }
        }
        // 小样本数不值得另建路径；高 DPI 下如果相邻圆可能相碰，保留逐圆的抗锯齿叠加。
        var dots = showMarkers && points.Count >= 16 && BatchSampleMarkers && size.Width / Math.Max(1, w.Count - 1) >= 2 * radius + 1
            ? new StreamGeometry() : null;
        var geometry = new StreamGeometry();
        using (var circles = dots?.Open())
        using (var path = geometry.Open())
        {
            circles?.SetFillRule(FillRule.NonZero);
            for (int i = 0; i < points.Count; i++)
            {
                var p = points[i]; var xy = new Point((p.Index - w.Start) * size.Width / Math.Max(1, w.Count - 1),
                    Y(p.Value));
                if (p.StartsSegment) path.BeginFigure(xy, false); else path.LineTo(xy);
                bool end = i + 1 == points.Count || points[i + 1].StartsSegment;
                if (end) path.EndFigure(false);
                // 放大到能分辨样本时画点；只有一个点的孤立段也要画点，否则它没有线段可见。
                if (!showMarkers && !(p.StartsSegment && end)) continue;
                if (clip && (xy.Y < -margin || xy.Y > size.Height + margin)) continue;
                if (circles is null) context.DrawEllipse(pen.Brush, null, xy, radius, radius);
                else
                {
                    var left = new Point(xy.X - radius, xy.Y);
                    var radii = new Size(radius, radius);
                    circles.BeginFigure(left);
                    circles.ArcTo(new(xy.X + radius, xy.Y), radii, 0, false, SweepDirection.Clockwise);
                    circles.ArcTo(left, radii, 0, false, SweepDirection.Clockwise);
                    circles.EndFigure(true);
                }
            }
        }
        if (dots is not null) context.DrawGeometry(pen.Brush, null, dots);
        context.DrawGeometry(null, pen, geometry);
    }

    /// <inheritdoc/>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var w = VisibleWindow;
        if (w.Count == 0 || Source is not { } s || e.Delta.Y == 0) return;
        int count = (int)Math.Clamp(Math.Round(w.Count * Math.Pow(0.65, e.Delta.Y)), 1, Math.Max(1, s.Available.Count));
        // null 左端表示跟随采集尾部。此时若把左端改成绝对序号，波形要等环形缓冲覆盖它才会再动。
        // 快照或已拖到历史的位置则围绕鼠标缩放，仍能对着同一个原始样本反复放大。
        long? start = KeepFollowingOnWheelZoom && _left is null ? null
            : w.Start + (long)Math.Round(Fraction(e.GetPosition(this).X) * (w.Count - count));
        SetWindow(start, count);
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || VisibleWindow.Count == 0) return;
        if (_dragPointer is not null) return;
        var point = e.GetPosition(this);
        if (!BeginCursorDrag(point)) { _dragX = point.X; _dragStart = VisibleWindow.Start; }
        _dragPointer = e.Pointer;
        e.Pointer.Capture(this); e.Handled = true;
    }
    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer != _dragPointer) return;
        if (_movingCursor is { } cursor) MoveCursor(cursor, e.GetPosition(this).X + _grabOffset);
        else if (_dragX is double x) SetWindow(_dragStart + (long)Math.Round((x - e.GetPosition(this).X)
            * Math.Max(1, VisibleWindow.Count - 1) / Math.Max(1, Bounds.Width)), _count);
    }
    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer == _dragPointer && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) EndDrag();
    }
    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (e.Pointer == _dragPointer) { _dragPointer = null; _dragX = null; _movingCursor = null; }
        base.OnPointerCaptureLost(e);
    }

    private void EndDrag()
    {
        var pointer = _dragPointer;
        _dragPointer = null; _dragX = null; _movingCursor = null;
        if (pointer?.Captured == this) pointer.Capture(null);
    }
}
