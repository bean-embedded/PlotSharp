using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using PlotSharp.Core;

namespace PlotSharp.Avalonia;

/// <summary>一次横向拖选提交的闭区间，单位与图的 X 轴相同。</summary>
public sealed class XRangeSelectedEventArgs(AxisRange range) : EventArgs
{
    /// <summary>按从小到大排列的已选区间。</summary>
    public AxisRange Range { get; } = range;
}

public sealed partial class PlotView
{
    /// <summary><see cref="IsXRangeSelectionEnabled"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<bool> IsXRangeSelectionEnabledProperty =
        AvaloniaProperty.Register<PlotView, bool>(nameof(IsXRangeSelectionEnabled));
    /// <summary><see cref="SelectedXRange"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<AxisRange?> SelectedXRangeProperty =
        AvaloniaProperty.Register<PlotView, AxisRange?>(nameof(SelectedXRange), defaultBindingMode: BindingMode.TwoWay,
            validate: range => range is null || AxisRange.IsValid(range.Value.Min, range.Value.Max));
    /// <summary>启用 Shift + 左键横向拖选。开始选择时暂停本图的实时跟随。</summary>
    public bool IsXRangeSelectionEnabled { get => GetValue(IsXRangeSelectionEnabledProperty); set => SetValue(IsXRangeSelectionEnabledProperty, value); }
    /// <summary>绘图区中高亮的业务坐标范围。支持双向绑定，设为 null 可清空。</summary>
    public AxisRange? SelectedXRange { get => GetValue(SelectedXRangeProperty); set => SetValue(SelectedXRangeProperty, value); }
    /// <summary>用户完成一次有效拖选时触发，可用于联动另一张图。程序设置高亮区间不会触发此事件。</summary>
    public event EventHandler<XRangeSelectedEventArgs>? XRangeSelected;

    // 拖动已选区间的边线时固定另一端。以业务坐标保存，使不同 DPI 上的命中宽度一致。
    private double? _fixedEdge;
    private bool _selecting;

    private bool TryPickEdge(Point point, out double opposite)
    {
        opposite = default;
        if (SelectedXRange is not { } range) return false;
        double Distance(double value) => value < ViewRange.X.Min || value > ViewRange.X.Max ? double.PositiveInfinity :
            Math.Abs(point.X - (Area.X + (value - ViewRange.X.Min) / ViewRange.X.Span * Area.Width));
        double a = Distance(range.Min), b = Distance(range.Max);
        if (Math.Min(a, b) > 5) return false;
        opposite = a <= b ? range.Max : range.Min;
        return true;
    }
    private AxisRange? _selectionPreview;
    private SelectionBand? _selectionBand;

    private AxisRange? DragRange(double pointerX)
    {
        var area = Area;
        double end = Math.Clamp(pointerX, area.X, area.Right);
        if (area.Width <= 0 || Math.Abs(end - _origin.X) < 3) return null;
        double X(double local) => double.Lerp(_initial.X.Min, _initial.X.Max, (local - area.X) / area.Width);
        double anchor = _fixedEdge ?? X(_origin.X), moved = X(end);
        double min = Math.Min(anchor, moved), max = Math.Max(anchor, moved);
        return AxisRange.IsValid(min, max) ? new(min, max) : null;
    }

    private void CancelSelection()
    {
        if (_selecting) _drag?.Capture(null);
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_selecting && e.Key == Key.Escape) { CancelSelection(); e.Handled = true; }
    }

    private SelectionBand EnsureSelectionBand()
    {
        if (_selectionBand != null) return _selectionBand;
        _selectionBand = new(this) { IsHitTestVisible = false, Focusable = true, IsTabStop = false, FocusAdorner = null };
        LogicalChildren.Add(_selectionBand);
        VisualChildren.Add(_selectionBand);
        InvalidateMeasure();
        return _selectionBand;
    }

    private void RefreshSelectionBand()
    {
        if (SelectedXRange.HasValue) EnsureSelectionBand();
        if (_surface != null) RequestPlotFrame();
        _selectionBand?.InvalidateVisual();
    }

    // 将选区放在单独的视觉子节点。移动指针时只失效这个节点，无须重新投影百万点曲线。
    private sealed class SelectionBand(PlotView owner) : Control
    {
        private static readonly IBrush Fill = new SolidColorBrush(Color.FromArgb(48, 90, 155, 238)).ToImmutable();
        private static readonly Pen Edge = new(Brushes.CornflowerBlue, 1);

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            DrawBand(context);
        }

        internal void DrawBand(DrawingContext context)
        {
            var selection = owner._selectionPreview ?? owner.SelectedXRange;
            if (selection is not { } range) return;
            var x = owner.ViewRange.X;
            double left = Math.Max(x.Min, range.Min), right = Math.Min(x.Max, range.Max);
            var area = owner.Area;
            if (right <= left || area.Width <= 0 || area.Height <= 0) return;
            double Pixel(double v) => area.X + (v - x.Min) / x.Span * area.Width;
            double a = Pixel(left), b = Pixel(right);
            using var clip = context.PushClip(area);
            context.FillRectangle(Fill, new Rect(a, area.Y, b - a, area.Height));
            if (range.Min >= x.Min) DrawEdge(a, "A");
            if (range.Max <= x.Max) DrawEdge(b, "B");
            void DrawEdge(double pixel, string name)
            {
                context.DrawLine(Edge, new(pixel, area.Y), new(pixel, area.Bottom));
                if (!owner.IsXRangeSelectionEnabled) return;
                var label = new FormattedText(name, System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, Typeface.Default, 12, Brushes.CornflowerBlue);
                context.DrawText(label, new(Math.Min(pixel + 3, area.Right - label.Width), area.Y + 2));
            }
        }
    }
}
