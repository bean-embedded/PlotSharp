using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using PlotSharp.Core;

namespace PlotSharp.Avalonia;

/// <summary>线性坐标的有序 XY 图。系列、视口和事件从 UI 线程访问。</summary>
public sealed partial class PlotView : Control
{
    /// <summary><see cref="Series"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<ObservableCollection<LineSeries>> SeriesProperty =
        AvaloniaProperty.Register<PlotView, ObservableCollection<LineSeries>>(nameof(Series));
    /// <summary><see cref="ShowGrid"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<bool> ShowGridProperty = AvaloniaProperty.Register<PlotView, bool>(nameof(ShowGrid), true);
    private readonly HashSet<LineSeries> _observed = [];
    private readonly ObservableCollection<LineSeries> _defaultSeries = [];
    private ObservableCollection<LineSeries>? _collection;
    private IPointer? _drag;
    private Point _origin;
    private PlotViewport _initial;
    /// <summary>在 UI 线程维护的系列集合，支持绑定和整体替换。</summary>
    public ObservableCollection<LineSeries> Series { get => GetValue(SeriesProperty) ?? _defaultSeries; set => SetValue(SeriesProperty, value); }
    /// <summary>显示横纵轴参考网格。</summary>
    public bool ShowGrid { get => GetValue(ShowGridProperty); set => SetValue(ShowGridProperty, value); }
    /// <summary>横轴标题及显示设置。</summary>
    public PlotAxis XAxis { get; } = new();
    /// <summary>纵轴标题及显示设置。</summary>
    public PlotAxis YAxis { get; } = new();
    /// <summary>横纵轴当前显示的业务坐标范围。</summary>
    public PlotViewport ViewRange { get; private set; } = new(new(0, 1), new(0, 1));
    /// <summary>实际视口变化后在 UI 线程通知宿主。</summary>
    public event EventHandler<ViewRangeChangedEventArgs>? ViewRangeChanged;

    /// <summary>创建空的通用 XY 曲线控件，初始范围为 0 到 1。</summary>
    public PlotView()
    {
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) => RequestPlotFrame();
        XAxis.PropertyChanged += OnAppearanceChanged;
        YAxis.PropertyChanged += OnAppearanceChanged;
    }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Observe(Series);
        ConfigurePresentation(TopLevel.GetTopLevel(this));
        BindSampleCursor(IsSampleCursorEnabled);
    }
    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        RemoveSurface();
        BindSampleCursor(false);
        Observe(null);
        _drag?.Capture(null);
        base.OnDetachedFromVisualTree(e);
    }
    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SeriesProperty && _collection != null) Observe(Series);
        if (change.Property == IsSampleCursorEnabledProperty) BindSampleCursor(IsSampleCursorEnabled && _collection != null);
        if (change.Property == UseWindowsPresentationProperty && _collection != null) ConfigurePresentation(TopLevel.GetTopLevel(this));
        if (change.Property == IsVisibleProperty && IsVisible) RequestPlotFrame();
        if (change.Property == ShowGridProperty) RequestPlotFrame();
        if (change.Property == SelectedXRangeProperty) RefreshSelectionBand();
        if (change.Property == IsXRangeSelectionEnabledProperty && !IsXRangeSelectionEnabled) CancelSelection();
        if (change.Property == BoundsProperty && change.OldValue is Rect old && old.Size != Bounds.Size)
        {
            RequestPlotFrame();
            CancelSelection();
            _cursorOverlay?.RequestRead();
        }
    }
    private void Observe(ObservableCollection<LineSeries>? collection)
    {
        if (_collection != null) _collection.CollectionChanged -= OnCollectionChanged;
        _collection = collection;
        if (collection != null) collection.CollectionChanged += OnCollectionChanged;
        RebindSeries();
    }
    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebindSeries();
    private void RebindSeries()
    {
        // Clear 会发 Reset，重复的系列引用也只订阅一次。
        foreach (var item in _observed) item.PropertyChanged -= OnAppearanceChanged;
        _observed.Clear();
        if (_collection != null)
            foreach (var item in _collection)
                if (_observed.Add(item)) item.PropertyChanged += OnAppearanceChanged;
        RebindStreams();
        _cursorOverlay?.RequestRead();
        RequestPlotFrame();
    }
    private void OnAppearanceChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == LineSeries.SourceProperty || e.Property == LineSeries.IsVisibleProperty) RebindStreams();
        _cursorOverlay?.RequestRead();
        RequestPlotFrame();
    }

    /// <summary>在 UI 线程同时设置横纵轴范围。</summary>
    public void SetViewRange(PlotViewport range) => Change(range, ViewRangeChangeReason.Programmatic);
    /// <summary>设置横轴并保留纵轴范围，可用于多图联动。</summary>
    public void SetXRange(AxisRange x) => SetViewRange(new(x, ViewRange.Y));
    private void Change(PlotViewport next, ViewRangeChangeReason reason)
    {
        if (next.X.Span <= 0 || next.Y.Span <= 0) throw new ArgumentOutOfRangeException(nameof(next));
        if (ViewRange == next) return;
        if (reason != ViewRangeChangeReason.Follow) PauseFollowing();
        if (next.X != ViewRange.X) CancelSelection();
        var previous = ViewRange;
        ViewRange = next;
        _cursorOverlay?.RequestRead();
        _selectionBand?.InvalidateVisual();
        RequestPlotFrame();
        ViewRangeChanged?.Invoke(this, new(previous, next, reason));
    }

    /// <summary>根据所有可见系列的有限坐标与数值适配视口。</summary>
    public void FitToData()
    {
        PauseFollowing();
        double l = double.PositiveInfinity, r = double.NegativeInfinity, b = l, t = r;
        foreach (var line in Series)
        {
            if (!line.IsVisible || line.Source?.Extent is not { } e) continue;
            l = Math.Min(l, e.Left); r = Math.Max(r, e.Right);
            b = Math.Min(b, e.Bottom); t = Math.Max(t, e.Top);
        }
        if (l > r) return;
        Change(new(Padded(l, r), Padded(b, t)), ViewRangeChangeReason.Fit);
    }
    private static AxisRange Padded(double min, double max)
    {
        double pad = min == max ? Math.Max(1, Math.Abs(min) * .05) : (max - min) * .04;
        double left = Math.Max(double.MinValue, min - pad), right = Math.Min(double.MaxValue, max + pad);
        if (AxisRange.IsValid(left, right)) return new(left, right);
        if (AxisRange.IsValid(min, max)) return new(min, max);
        // 双端相距超过 double 可表示跨度时，以可表示的最大居中视口展示。
        return new(-double.MaxValue / 2, double.MaxValue / 2);
    }

    private Rect Area => new(68, 26, Math.Max(0, Bounds.Width - 90), Math.Max(0, Bounds.Height - 78));
    /// <summary>将控件内的 DIP 位置转换为业务坐标，绘图区外返回 false。</summary>
    public bool TryGetDataPosition(Point local, out double x, out double y)
    {
        x = y = default;
        var a = Area;
        if (a.Width <= 0 || a.Height <= 0 || !a.Contains(local)) return false;
        x = double.Lerp(ViewRange.X.Min, ViewRange.X.Max, (local.X - a.X) / a.Width);
        y = double.Lerp(ViewRange.Y.Max, ViewRange.Y.Min, (local.Y - a.Y) / a.Height);
        return true;
    }

    /// <inheritdoc/>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_selecting) { e.Handled = true; return; }
        if (e.Delta.Y == 0 || !TryGetDataPosition(e.GetPosition(this), out var x, out var y)) return;
        double factor = Math.Pow(.8, Math.Clamp(e.Delta.Y, -10, 10));
        var v = ViewRange;
        Interact(x + (v.X.Min - x) * factor, x + (v.X.Max - x) * factor,
                 y + (v.Y.Min - y) * factor, y + (v.Y.Max - y) * factor);
        e.Handled = true;
    }
    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_drag != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _origin = e.GetPosition(this);
        if (!TryGetDataPosition(_origin, out _, out _)) return;
        _cursorOverlay?.Clear();
        _initial = ViewRange;
        _drag = e.Pointer;
        _drag.Capture(this);
        double opposite = 0;
        bool newRange = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (IsXRangeSelectionEnabled && (newRange || TryPickEdge(_origin, out opposite)))
        {
            PauseFollowing();
            _fixedEdge = newRange ? null : opposite;
            _selecting = true;
            EnsureSelectionBand().Focus();
        }
        e.Handled = true;
    }
    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag == null && e.Pointer.Type != PointerType.Touch) _cursorOverlay?.Track(e.Pointer, e.GetPosition(this));
        if (_drag != e.Pointer || Area.Width <= 0 || Area.Height <= 0) return;
        if (_selecting)
        {
            _selectionPreview = DragRange(e.GetPosition(this).X);
            RefreshSelectionBand();
            e.Handled = true;
            return;
        }
        var delta = e.GetPosition(this) - _origin;
        double dx = -delta.X / Area.Width * _initial.X.Span, dy = delta.Y / Area.Height * _initial.Y.Span;
        Interact(_initial.X.Min + dx, _initial.X.Max + dx, _initial.Y.Min + dy, _initial.Y.Max + dy);
    }
    private void Interact(double left, double right, double bottom, double top)
    {
        if (AxisRange.IsValid(left, right) && AxisRange.IsValid(bottom, top))
            Change(new(new(left, right), new(bottom, top)), ViewRangeChangeReason.Interaction);
    }
    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag != e.Pointer || e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var selected = _selecting ? DragRange(e.GetPosition(this).X) : null;
        e.Pointer.Capture(null);
        if (e.Pointer.Type != PointerType.Touch) _cursorOverlay?.Track(e.Pointer, e.GetPosition(this));
        if (selected is { } range)
        {
            SetCurrentValue(SelectedXRangeProperty, (AxisRange?)range);
            XRangeSelected?.Invoke(this, new(range));
            e.Handled = true;
        }
    }
    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drag != e.Pointer) return;
        _drag = null;
        if (!_selecting) return;
        _fixedEdge = null;
        _selecting = false;
        _selectionPreview = null;
        RefreshSelectionBand();
    }
}
