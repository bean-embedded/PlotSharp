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
    public static readonly StyledProperty<ObservableCollection<LineSeries>> SeriesProperty =
        AvaloniaProperty.Register<PlotView, ObservableCollection<LineSeries>>(nameof(Series));
    public static readonly StyledProperty<bool> ShowGridProperty = AvaloniaProperty.Register<PlotView, bool>(nameof(ShowGrid), true);
    private readonly HashSet<LineSeries> _observed = [];
    private readonly ObservableCollection<LineSeries> _defaultSeries = [];
    private ObservableCollection<LineSeries>? _collection;
    private IPointer? _drag;
    private Point _origin;
    private PlotViewport _initial;
    public ObservableCollection<LineSeries> Series { get => GetValue(SeriesProperty) ?? _defaultSeries; set => SetValue(SeriesProperty, value); }
    public bool ShowGrid { get => GetValue(ShowGridProperty); set => SetValue(ShowGridProperty, value); }
    public PlotAxis XAxis { get; } = new();
    public PlotAxis YAxis { get; } = new();
    public PlotViewport ViewRange { get; private set; } = new(new(0, 1), new(0, 1));
    public event EventHandler<ViewRangeChangedEventArgs>? ViewRangeChanged;

    public PlotView()
    {
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        XAxis.PropertyChanged += OnAppearanceChanged;
        YAxis.PropertyChanged += OnAppearanceChanged;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Observe(Series);
    }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Observe(null);
        _drag?.Capture(null);
        base.OnDetachedFromVisualTree(e);
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SeriesProperty && _collection != null) Observe(Series);
        if (change.Property == ShowGridProperty) InvalidateVisual();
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
        InvalidateVisual();
    }
    private void OnAppearanceChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == LineSeries.SourceProperty || e.Property == LineSeries.IsVisibleProperty) RebindStreams();
        InvalidateVisual();
    }

    public void SetViewRange(PlotViewport range) => Change(range, ViewRangeChangeReason.Programmatic);
    public void SetXRange(AxisRange x) => SetViewRange(new(x, ViewRange.Y));
    private void Change(PlotViewport next, ViewRangeChangeReason reason)
    {
        if (next.X.Span <= 0 || next.Y.Span <= 0) throw new ArgumentOutOfRangeException(nameof(next));
        if (ViewRange == next) return;
        if (reason != ViewRangeChangeReason.Follow) PauseFollowing();
        var previous = ViewRange;
        ViewRange = next;
        InvalidateVisual();
        ViewRangeChanged?.Invoke(this, new(previous, next, reason));
    }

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
    public bool TryGetDataPosition(Point local, out double x, out double y)
    {
        x = y = default;
        var a = Area;
        if (a.Width <= 0 || a.Height <= 0 || !a.Contains(local)) return false;
        x = double.Lerp(ViewRange.X.Min, ViewRange.X.Max, (local.X - a.X) / a.Width);
        y = double.Lerp(ViewRange.Y.Max, ViewRange.Y.Min, (local.Y - a.Y) / a.Height);
        return true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.Delta.Y == 0 || !TryGetDataPosition(e.GetPosition(this), out var x, out var y)) return;
        double factor = Math.Pow(.8, Math.Clamp(e.Delta.Y, -10, 10));
        var v = ViewRange;
        Interact(x + (v.X.Min - x) * factor, x + (v.X.Max - x) * factor,
                 y + (v.Y.Min - y) * factor, y + (v.Y.Max - y) * factor);
        e.Handled = true;
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_drag != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _origin = e.GetPosition(this);
        if (!TryGetDataPosition(_origin, out _, out _)) return;
        _initial = ViewRange;
        _drag = e.Pointer;
        _drag.Capture(this);
        e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag != e.Pointer || Area.Width <= 0 || Area.Height <= 0) return;
        var delta = e.GetPosition(this) - _origin;
        double dx = -delta.X / Area.Width * _initial.X.Span, dy = delta.Y / Area.Height * _initial.Y.Span;
        Interact(_initial.X.Min + dx, _initial.X.Max + dx, _initial.Y.Min + dy, _initial.Y.Max + dy);
    }
    private void Interact(double left, double right, double bottom, double top)
    {
        if (AxisRange.IsValid(left, right) && AxisRange.IsValid(bottom, top))
            Change(new(new(left, right), new(bottom, top)), ViewRangeChangeReason.Interaction);
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag == e.Pointer && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) e.Pointer.Capture(null);
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drag == e.Pointer) _drag = null;
    }
}
