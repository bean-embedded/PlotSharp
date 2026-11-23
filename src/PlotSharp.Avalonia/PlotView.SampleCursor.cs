using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using PlotSharp.Core;

namespace PlotSharp.Avalonia;

/// <summary>一条可见曲线在读数线附近的原始样本。缺口内部 Sample 为空，精确命中缺样时保留原始 X/Y。</summary>
public readonly record struct SeriesCursorReading(LineSeries Series, XySample? Sample, bool IsGap);

/// <summary>指针的业务 X 坐标及同一次读取的各系列结果，按图中系列顺序排列。</summary>
public sealed record SampleCursorReadout(double X, ImmutableArray<SeriesCursorReading> Readings);

public sealed partial class PlotView
{
    /// <summary><see cref="IsSampleCursorEnabled"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<bool> IsSampleCursorEnabledProperty =
        AvaloniaProperty.Register<PlotView, bool>(nameof(IsSampleCursorEnabled));
    /// <summary>启用指针读数线，按帧查询可见系列。默认为关闭。</summary>
    public bool IsSampleCursorEnabled { get => GetValue(IsSampleCursorEnabledProperty); set => SetValue(IsSampleCursorEnabledProperty, value); }
    /// <summary><see cref="SampleCursor"/> 的只读 Avalonia 属性标识。</summary>
    public static readonly DirectProperty<PlotView, SampleCursorReadout?> SampleCursorProperty =
        AvaloniaProperty.RegisterDirect<PlotView, SampleCursorReadout?>(nameof(SampleCursor), plot => plot.SampleCursor);
    /// <summary>最近一帧的原始读数，宿主可绑定此属性。移出绘图区、拖动或卸载后为空。</summary>
    public SampleCursorReadout? SampleCursor => _sampleCursor;
    private SampleCursorReadout? _sampleCursor;
    private SampleCursorOverlay? _cursorOverlay;

    private void BindSampleCursor(bool enabled)
    {
        if (enabled && _cursorOverlay == null)
        {
            _cursorOverlay = new(this) { IsHitTestVisible = false };
            VisualChildren.Add(_cursorOverlay);
            InvalidateMeasure();
        }
        else if (!enabled && _cursorOverlay is { } old)
        {
            _cursorOverlay = null;
            VisualChildren.Remove(old);
            _surface?.Request();
            SetAndRaise(SampleCursorProperty, ref _sampleCursor, null);
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        if (_drag == null && e.Pointer.Type != PointerType.Touch) _cursorOverlay?.Track(e.Pointer, e.GetPosition(this));
    }

    /// <inheritdoc/>
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (e.Pointer.Type != PointerType.Touch) _cursorOverlay?.Leave(e.Pointer);
    }

    private static readonly Pen LightLine = new(Brushes.DimGray, 1, DashStyle.Dash);
    private static readonly Pen DarkLine = new(Brushes.Silver, 1, DashStyle.Dash);
    private readonly Dictionary<UniformChannelSource, XyHit> _groupHits = [];

    internal void UpdateSampleCursor(Point? position)
    {
        if (position is not { } pos || !TryGetDataPosition(pos, out var x, out _))
        {
            SetAndRaise(SampleCursorProperty, ref _sampleCursor, null);
            return;
        }
        // 离屏场景也使用各通道真实数据源，同一组在同一读锁下取样。
        if (_collection == null) BindUniformSources(Series);
        foreach (var group in _uniformGroups)
        {
            lock (group.Key.ReadGate)
                foreach (var source in group) _groupHits[source] = source.LookupLocked(x);
        }
        var readings = ImmutableArray.CreateBuilder<SeriesCursorReading>(Series.Count);
        foreach (var series in Series)
        {
            if (!series.IsVisible || series.Source is not { } source) continue;
            var hit = source is UniformChannelSource uniform ? _groupHits[uniform] : source.Lookup(x);
            readings.Add(new(series, hit.Sample, hit.IsGap));
        }
        _groupHits.Clear();
        var snapshot = readings.Count == 0 ? null : new SampleCursorReadout(x, readings.DrainToImmutable());
        SetAndRaise(SampleCursorProperty, ref _sampleCursor, snapshot);
    }

    internal void DrawSampleCursor(DrawingContext context)
    {
        if (SampleCursor is not { } cursor) return;
        var range = ViewRange.X;
        if (cursor.X < range.Min || cursor.X > range.Max) return;
        var area = Area;
        double x = area.X + (cursor.X - range.Min) / range.Span * area.Width;
        context.DrawLine(ActualThemeVariant == ThemeVariant.Dark ? DarkLine : LightLine, new(x, area.Y), new(x, area.Bottom));
    }

    private sealed class SampleCursorOverlay(PlotView owner) : Control
    {
        private IPointer? _activePointer;
        private Point? _pointer;
        private bool _queued;

        internal void Track(IPointer pointer, Point point)
        {
            if (!owner.Area.Contains(point)) { Leave(pointer); return; }
            _activePointer = pointer;
            var previous = _pointer;
            _pointer = point;
            if (previous?.X != point.X) RequestRead();
        }

        // 鼠标和笔可以交替悬停。较早指针的退出事件只能清除它自己的位置。
        internal void Leave(IPointer pointer)
        {
            if (_activePointer == pointer) Clear();
        }

        internal void Clear()
        {
            _activePointer = null;
            _pointer = null;
            if (owner._sampleCursor == null) return;
            owner._surface?.Request();
            owner.SetAndRaise(SampleCursorProperty, ref owner._sampleCursor, null);
            InvalidateVisual();
        }

        internal void RequestRead()
        {
            if (owner._surface != null)
            {
                if (_pointer.HasValue) owner._surface.RequestPointer(owner.IsFollowing && owner._streams.Length != 0);
                return;
            }
            if (_queued || !_pointer.HasValue || TopLevel.GetTopLevel(owner) is not { } root) return;
            _queued = true;
            root.RequestAnimationFrame(Read);
        }

        internal void ReadCurrent()
        {
            if (_pointer is { } point) owner.UpdateSampleCursor(point);
        }

        private void Read(TimeSpan elapsed)
        {
            _queued = false;
            // 卸载或关闭后，旧窗口队列里最后一个回调不能再发布读数。
            if (owner._cursorOverlay != this || _pointer is not { } pos) return;
            owner.UpdateSampleCursor(pos);
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            owner.DrawSampleCursor(context);
        }
    }
}
