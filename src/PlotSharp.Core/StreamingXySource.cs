using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace PlotSharp.Core;

/// <summary>统计和保留区间来自同一次读取。覆盖数表示因容量而淘汰的点数。</summary>
public readonly record struct SourceStatistics(long TotalAccepted, int RetainedCount, long EvictedCount,
    (double Min, double Max)? RetainedXRange);

/// <summary>请求区间、实际保留的原始样本及同一提交版本的统计。</summary>
public sealed record XyCapture(AxisRange RequestedRange, StaticXySource Samples, SourceStatistics Statistics);

/// <summary>单路有界 XY 历史。成功提交一批后即可复用输入数组；不同源可由各自的采集线程写入。</summary>
public sealed class StreamingXySource : XySource, ILiveXySource
{
    private static readonly Meter Meter = new("PlotSharp.Core.Xy");
    private static readonly Histogram<double> AppendTime = Meter.CreateHistogram<double>("plotsharp.xy.append.duration", "ms");
    private readonly XySample[] _storage;
    private readonly object _gate = new();
    private int _first, _count;
    private long _accepted;
    private event Action? SamplesAppended;
    event Action? ILiveXySource.Updated { add => SamplesAppended += value; remove => SamplesAppended -= value; }
    double? ILiveXySource.LatestX => GetStatistics().RetainedXRange?.Max;

    /// <summary>创建固定点数容量的单路缓冲。</summary>
    public StreamingXySource(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _storage = new XySample[capacity];
    }

    /// <summary>每路最多保留的原始点数。</summary>
    public int Capacity => _storage.Length;
    private XyWindow Window => new(_storage, _first, _count);

    /// <summary>整批校验并复制输入。成功返回后可归还输入缓冲，超过容量时保留最新点。</summary>
    public void Append(ReadOnlySpan<double> x, ReadOnlySpan<double> y, bool breakBeforeFirst = false)
    {
        if (x.Length != y.Length) throw new ArgumentException("X and Y lengths must match.", nameof(y));
        AppendCore(x, y, default, breakBeforeFirst);
    }

    /// <summary>整批校验并复制输入。成功返回后可归还输入缓冲，超过容量时保留最新点。</summary>
    public void Append(ReadOnlySpan<XySample> samples) => AppendCore(default, default, samples, false);

    private void AppendCore(ReadOnlySpan<double> x, ReadOnlySpan<double> y, ReadOnlySpan<XySample> samples, bool breakBeforeFirst)
    {
        int length = samples.IsEmpty ? x.Length : samples.Length;
        if (length == 0) return;
        long begin = AppendTime.Enabled ? Stopwatch.GetTimestamp() : 0;
        lock (_gate)
        {
            // 先校验整批（包括超容量时将被淘汰的前缀），失败时历史和统计都保持原值。
            var nextTotal = checked(_accepted + length);
            double previous = _count == 0 ? double.NegativeInfinity : Window[^1].X;
            for (int i = 0; i < length; i++)
            {
                double next = samples.IsEmpty ? x[i] : samples[i].X;
                if (!double.IsFinite(next) || next < previous)
                    throw new ArgumentException("X coordinates must be finite and nondecreasing.");
                previous = next;
            }
            int keep = Math.Min(length, Capacity);
            int evict = Math.Max(0, _count - (Capacity - keep));
            _first = Offset(_first, evict);
            _count -= evict;
            int write = Offset(_first, _count);
            for (int i = length - keep; i < length; i++)
            {
                _storage[write] = samples.IsEmpty ? new(x[i], y[i], i == 0 && breakBeforeFirst) : samples[i];
                if (++write == Capacity) write = 0;
            }
            _count += keep;
            _accepted = nextTotal;
        }
        if (begin != 0) AppendTime.Record(Stopwatch.GetElapsedTime(begin).TotalMilliseconds);
        SamplesAppended?.Invoke();
    }

    private int Offset(int start, int length) => length < Capacity - start ? start + length : length - (Capacity - start);

    /// <summary>在一次读取内取得累计接收、覆盖和仍可读取的坐标范围。</summary>
    public SourceStatistics GetStatistics()
    {
        lock (_gate) return Statistics();
    }

    private SourceStatistics Statistics() =>
        new(_accepted, _count, _accepted - _count, _count == 0 ? null : (Window[0].X, Window[^1].X));

    /// <summary>复制请求闭区间内仍保留的点，与统计共用一个版本。返回后采集继续覆盖也可独立回看。</summary>
    public XyCapture CaptureRange(AxisRange x)
    {
        XySample[] samples;
        SourceStatistics statistics;
        lock (_gate)
        {
            var view = Window;
            var range = view.FindRange(x);
            samples = new XySample[range.End.Value - range.Start.Value];
            for (int i = 0; i < samples.Length; i++) samples[i] = view[range.Start.Value + i];
            statistics = Statistics();
        }
        return new(x, StaticXySource.FromOwnedArray(samples), statistics);
    }

    /// <inheritdoc/>
    public override bool TryGetNearestSample(double x, out XySample sample)
    {
        lock (_gate) return Window.TryGetNearestSample(x, out sample);
    }

    internal override void Project(AxisRange range, int columns, List<XySample> result)
    {
        lock (_gate) Window.Project(range, columns, result);
    }

    internal override (double Left, double Right, double Bottom, double Top)? Extent
    {
        get
        {
            lock (_gate) return Window.Measure();
        }
    }
}
