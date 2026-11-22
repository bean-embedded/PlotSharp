using System.Globalization;
using Avalonia;
using Avalonia.Media;
using PlotSharp.Core;

namespace PlotSharp.Avalonia;

public sealed partial class WaveformView
{
    /// <summary><see cref="IsCursorMeasurementEnabled"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<bool> IsCursorMeasurementEnabledProperty =
        AvaloniaProperty.Register<WaveformView, bool>(nameof(IsCursorMeasurementEnabled));
    /// <summary>在内置冻结/触发快照上启用 A/B。关闭测量或更换数据源时清除游标；实时源始终保留拖动平移。</summary>
    public bool IsCursorMeasurementEnabled
    {
        get => GetValue(IsCursorMeasurementEnabledProperty);
        set => SetValue(IsCursorMeasurementEnabledProperty, value);
    }

    /// <summary><see cref="Cursors"/> 的 Avalonia 属性标识。</summary>
    public static readonly DirectProperty<WaveformView, SampleCursors> CursorsProperty =
        AvaloniaProperty.RegisterDirect<WaveformView, SampleCursors>(nameof(Cursors), view => view.Cursors);
    private SampleCursors _cursors;
    /// <summary>只读、可绑定的绝对序号，和窗口的像素坐标无关。配合快照的 Measure 方法取值。</summary>
    public SampleCursors Cursors => _cursors;

    private enum Handle { A, B }
    private Handle? _movingCursor;
    private double _grabOffset;
    private const double HitRadius = 6, TagWidth = 18, TagHeight = 18;
    // 两根测量线只区分颜色；统一创建画笔，避免线宽、划长或间距各自变化。
    private static Pen CursorPen(string color) => new(Brush.Parse(color), 1, DashStyle.Dash);
    private static readonly Pen CursorA = CursorPen("#FFD36B"), CursorB = CursorPen("#73DDEB");
    private FormattedText? _labelA, _labelB;
    private static FormattedText Label(string text) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        Typeface.Default, 12, Brushes.Black);

    private void SetCursors(SampleCursors value)
    {
        if (SetAndRaise(CursorsProperty, ref _cursors, value)) InvalidateVisual();
    }

    private void ResetMeasurement()
    {
        EndDrag();
        SetCursors(default);
    }

    // 只把窗口内的游标投影到屏幕，越界则隐藏（不是夹到边缘）；平移回来仍能看到同一序号。
    private double? CursorX(long? index) => index is long i && i >= VisibleWindow.Start && i < VisibleWindow.End
        ? (i - VisibleWindow.Start) * Bounds.Width / Math.Max(1, VisibleWindow.Count - 1) : null;

    private Rect TagBounds(Handle handle, double x) => new(Math.Clamp(x - TagWidth / 2, 0, Math.Max(0, Bounds.Width - TagWidth)),
        handle == Handle.A ? 0 : Math.Max(0, Bounds.Height - TagHeight), TagWidth, TagHeight);

    private void DrawCursors(DrawingContext context)
    {
        Draw(Handle.A, CursorX(Cursors.A), CursorA, _labelA ??= Label("A"));
        Draw(Handle.B, CursorX(Cursors.B), CursorB, _labelB ??= Label("B"));
        void Draw(Handle handle, double? pos, Pen pen, FormattedText label)
        {
            if (pos is not double x) return;
            context.DrawLine(pen, new(x, 0), new(x, Bounds.Height));
            var tag = TagBounds(handle, x);
            context.DrawRectangle(pen.Brush, null, tag);
            context.DrawText(label, new(tag.Center.X - label.Width / 2, tag.Center.Y - label.Height / 2));
        }
    }

    private bool BeginCursorDrag(Point p)
    {
        if (!IsCursorMeasurementEnabled || Source is not (FrozenWaveform or FrozenWaveformGroup)) return false;
        // 前两次点击依次放置 A/B，允许选中同一样本。其后拖线调整，空白区域仍然平移。
        Handle? handle = Cursors.A is null ? Handle.A : Cursors.B is null ? Handle.B : null;
        _grabOffset = 0;
        if (handle is null)
        {
            double? ax = CursorX(Cursors.A), bx = CursorX(Cursors.B);
            double da = Math.Abs((ax ?? double.PositiveInfinity) - p.X), db = Math.Abs((bx ?? double.PositiveInfinity) - p.X);
            // 重合时仍能通过上方的 A 标签和下方的 B 标签独立抓取。
            if (ax is double a && TagBounds(Handle.A, a).Contains(p)) handle = Handle.A;
            else if (bx is double b && TagBounds(Handle.B, b).Contains(p)) handle = Handle.B;
            else if (Math.Min(da, db) <= HitRadius) handle = da <= db ? Handle.A : Handle.B;
            else return false;
            // 抓住标签边缘时不让游标瞬移到鼠标所在的采样点。
            _grabOffset = (handle == Handle.A ? ax : bx)!.Value - p.X;
        }
        else MoveCursor(handle.Value, p.X);
        _movingCursor = handle;
        return true;
    }

    private void MoveCursor(Handle handle, double x)
    {
        long index = IndexAt(x);
        SetCursors(handle == Handle.A ? Cursors with { A = index } : Cursors with { B = index });
    }
}
