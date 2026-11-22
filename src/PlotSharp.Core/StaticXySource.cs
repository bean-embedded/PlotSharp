namespace PlotSharp.Core;

/// <summary>业务坐标范围。创建视口时要求端点及跨度有限，区间查询包含两端。</summary>
public readonly record struct AxisRange
{
    /// <summary>创建具有有限正跨度的闭区间。</summary>
    public AxisRange(double min, double max)
    {
        if (!IsValid(min, max)) throw new ArgumentOutOfRangeException(nameof(max), "Expected a finite increasing range.");
        Min = min;
        Max = max;
    }

    /// <summary>区间下界。</summary>
    public double Min { get; }
    /// <summary>区间上界。</summary>
    public double Max { get; }
    /// <summary>上界与下界的差。</summary>
    public double Span => Max - Min;
    internal static bool IsValid(double min, double max) => min < max && double.IsFinite(max - min);
}

/// <summary>横纵轴分别使用业务单位的当前视口。</summary>
public readonly record struct PlotViewport(AxisRange X, AxisRange Y);

/// <summary>BreakBefore 表示从当前有效点重新起笔。非有限 Y 保留原值，绘制时断线。</summary>
public readonly record struct XySample(double X, double Y, bool BreakBefore = false);

// 空样本可表示越界或断段内部；精确命中非有限值时保留原始样本。
internal readonly record struct XyHit(XySample? Sample, bool IsGap)
{
    internal static XyHit Gap => new(null, true);
    internal static XyHit At(XySample sample) => new(sample, !double.IsFinite(sample.Y));
}

/// <summary>按非递减 X 组织的一路原始曲线，可在多个视图中共享。</summary>
public abstract class XySource
{
    internal XySource() { }
    /// <summary>按 X 读取最近的原始点。等距离选较小 X，重复 X 取末点；越界或落在缺口内返回 false。</summary>
    public virtual bool TryGetNearestSample(double x, out XySample sample)
    {
        var hit = Lookup(x).Sample;
        sample = hit.GetValueOrDefault();
        return hit.HasValue;
    }
    internal abstract XyHit Lookup(double x);
    internal abstract (double Left, double Right, double Bottom, double Top)? Extent { get; }
    internal abstract void Project(AxisRange range, int columns, List<XySample> result);
}

/// <summary>拥有独立副本的静态有序 XY 数据。创建完成后可由多个线程或视图共享。</summary>
public sealed class StaticXySource : XySource
{
    private readonly XySample[] _samples;
    private readonly StaticXyIndex? _index;
    internal override (double Left, double Right, double Bottom, double Top)? Extent { get; }

    /// <summary>校验并复制原始样本，X 须有限且非递减。构造完成后可复用输入。</summary>
    public StaticXySource(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        if (x.Length != y.Length) throw new ArgumentException("X and Y lengths must match.", nameof(y));
        _samples = new XySample[x.Length];
        for (int i = 0; i < x.Length; i++) _samples[i] = new(x[i], y[i]);
        Extent = Window.Measure(validate: true);
        _index = StaticXyIndex.Create(_samples);
    }

    /// <summary>校验并复制原始样本，X 须有限且非递减。构造完成后可复用输入。</summary>
    public StaticXySource(ReadOnlySpan<XySample> samples) : this(samples.ToArray()) { }

    internal static StaticXySource FromOwnedArray(XySample[] samples) => new(samples);

    private StaticXySource(XySample[] owned)
    {
        _samples = owned;
        Extent = Window.Measure(validate: true);
        _index = StaticXyIndex.Create(_samples);
    }

    /// <summary>原始样本数，包含重复 X 及缺样点。</summary>
    public int Count => _samples.Length;
    /// <summary>按原始写入顺序读取指定下标的样本。</summary>
    public XySample this[int index] => _samples[index];

    private XyWindow Window => new(_samples, 0, Count);

    /// <summary>返回所有落入闭区间的原始点所占的半开索引区间，保留重复 X。</summary>
    public Range FindRange(AxisRange x) => Window.FindRange(x);
    internal override XyHit Lookup(double x) => Window.Lookup(x);
    internal override void Project(AxisRange range, int columns, List<XySample> result) => Window.Project(range, columns, result, _index);
}
