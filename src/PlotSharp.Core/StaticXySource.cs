namespace PlotSharp.Core;

/// <summary>业务坐标范围。创建视口时要求端点及跨度有限，区间查询包含两端。</summary>
public readonly record struct AxisRange
{
    public AxisRange(double min, double max)
    {
        if (!IsValid(min, max)) throw new ArgumentOutOfRangeException(nameof(max), "Expected a finite increasing range.");
        Min = min;
        Max = max;
    }

    public double Min { get; }
    public double Max { get; }
    public double Span => Max - Min;
    internal static bool IsValid(double min, double max) => min < max && double.IsFinite(max - min);
}

public readonly record struct PlotViewport(AxisRange X, AxisRange Y);

/// <summary>BreakBefore 表示从当前有效点重新起笔。非有限 Y 保留原值，绘制时断线。</summary>
public readonly record struct XySample(double X, double Y, bool BreakBefore = false);

public abstract class XySource
{
    internal XySource() { }
    public abstract bool TryGetNearestSample(double x, out XySample sample);
    internal abstract (double Left, double Right, double Bottom, double Top)? Extent { get; }
    internal abstract void Project(AxisRange range, int columns, List<XySample> result);
}

/// <summary>拥有独立副本的静态有序 XY 数据。创建完成后可由多个线程或视图共享。</summary>
public sealed class StaticXySource : XySource
{
    private readonly XySample[] _samples;
    private readonly StaticXyIndex? _index;
    internal override (double Left, double Right, double Bottom, double Top)? Extent { get; }

    public StaticXySource(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        if (x.Length != y.Length) throw new ArgumentException("X and Y lengths must match.", nameof(y));
        _samples = new XySample[x.Length];
        for (int i = 0; i < x.Length; i++) _samples[i] = new(x[i], y[i]);
        Extent = Window.Measure(validate: true);
        _index = StaticXyIndex.Create(_samples);
    }

    public StaticXySource(ReadOnlySpan<XySample> samples) : this(samples.ToArray()) { }

    internal static StaticXySource FromOwnedArray(XySample[] samples) => new(samples);

    private StaticXySource(XySample[] owned)
    {
        _samples = owned;
        Extent = Window.Measure(validate: true);
        _index = StaticXyIndex.Create(_samples);
    }

    public int Count => _samples.Length;
    public XySample this[int index] => _samples[index];

    private XyWindow Window => new(_samples, 0, Count);

    /// <summary>返回所有落入闭区间的原始点所占的半开索引区间，保留重复 X。</summary>
    public Range FindRange(AxisRange x) => Window.FindRange(x);
    public override bool TryGetNearestSample(double x, out XySample sample) => Window.TryGetNearestSample(x, out sample);
    internal override void Project(AxisRange range, int columns, List<XySample> result) => Window.Project(range, columns, result, _index);
}
