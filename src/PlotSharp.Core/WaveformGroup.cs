using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace PlotSharp.Core;

/// <summary>共用采样时钟的通道组。单通道接口读取 CH1；多通道读数和绘图应使用成组接口，避免混用两个写入批次。</summary>
public abstract class WaveformGroup : IWaveformSource
{
    private static readonly Meter Meter = new("PlotSharp.Core");
    private static readonly Histogram<double> ProjectionTime = Meter.CreateHistogram<double>("plotsharp.project.locked", "ms");
    private protected readonly SampleStore[] Stores;
    private protected readonly object Gate = new();
    internal WaveformGroup(SampleStore[] stores, double rate) => (Stores, SampleRate) = (stores, rate);

    internal object ReadGate => Gate;
    internal SampleStore StoreAt(int channel) => Stores[channel];

    /// <summary>共用同一采样时钟的通道数。</summary>
    public int ChannelCount => Stores.Length;
    /// <inheritdoc/>
    public double SampleRate { get; }
    /// <inheritdoc/>
    public SampleWindow Available { get { lock (Gate) return Stores[0].Available; } }
    /// <inheritdoc/>
    public bool TryRead(long index, out float value) { lock (Gate) return Stores[0].TryRead(index, out value); }
    /// <inheritdoc/>
    public SampleWindow Project(long? start, int count, int pixelWidth, List<TracePoint> destination)
    { lock (Gate) return Stores[0].Project(start, count, pixelWidth, destination); }

    /// <summary>一次读同一序号的所有通道。若序号已被覆盖，返回 false 且不修改 values。NaN 只表示该通道缺样。</summary>
    public bool TryReadFrame(long index, Span<float> values)
    {
        if (values.Length < ChannelCount) throw new ArgumentException("One value per channel is required.", nameof(values));
        lock (Gate)
        {
            if (!Stores[0].TryRead(index, out var first)) return false;
            values[0] = first;
            for (int c = 1; c < ChannelCount; c++) Stores[c].TryRead(index, out values[c]);
            return true;
        }
    }

    /// <summary>同一把锁内确定窗口并查询各路；每路使用独立输出列表，传 null 表示隐藏该路、跳过其查询。</summary>
    public SampleWindow ProjectChannels(long? start, int count, int pixelWidth, ReadOnlySpan<List<TracePoint>?> destinations)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelWidth);
        if (destinations.Length != ChannelCount) throw new ArgumentException("One list slot per channel is required.", nameof(destinations));
        SampleWindow window;
        bool measure = ProjectionTime.Enabled;
        double elapsed = 0;
        lock (Gate)
        {
            // 在拿到锁后才计时；退出锁后才通知监听器，避免把排队或诊断回调算进投影。
            long begin = measure ? Stopwatch.GetTimestamp() : 0;
            window = Stores[0].ResolveWindow(start, count);
            for (int c = 0; c < ChannelCount; c++)
                if (destinations[c] is { } output) Stores[c].ProjectWindow(window, pixelWidth, output);
            if (measure) elapsed = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
        }
        if (measure) ProjectionTime.Record(elapsed);
        return window;
    }
}

/// <summary>等间隔同步采集；容量和触发窗口均以“每路的样本数”计，不是交错数组的元素数。</summary>
public sealed class SynchronizedWaveformBuffer : WaveformGroup, IWaveformUpdateSource
{
    /// <inheritdoc />
    public event Action? SamplesAppended;
    private SingleTrigger? _armed;
    private int _triggerChannel;
    // 0 表示单次；连续模式在布防时合并边沿限速与释抑，采样循环只比较一个距离。
    private long _rearmDistance;
    private float _previous;
    private long? _edgeIndex;
    private FrozenWaveformGroup? _capture;
    /// <summary>每路最多保留的原始点数。</summary>
    public int Capacity { get; }
    /// <summary>最后一份完整捕获。连续模式会替换引用，不修改已经交给调用者的快照。</summary>
    public FrozenWaveformGroup? Capture { get { lock (Gate) return _capture; } }

    /// <summary>创建按完整交错帧写入的同步缓冲。容量按每路样本数计算。</summary>
    public SynchronizedWaveformBuffer(int channelCount, int capacity, double sampleRate)
        : base(CreateStores(channelCount, capacity, sampleRate), sampleRate) => Capacity = capacity;

    private static SampleStore[] CreateStores(int channels, int capacity, double rate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        if (!double.IsFinite(rate) || rate <= 0) throw new ArgumentOutOfRangeException(nameof(rate));
        return Enumerable.Range(0, channels).Select(_ => new SampleStore(capacity)).ToArray();
    }

    /// <summary>输入排列为 [时刻0的CH1, CH2, …, 时刻1的CH1, CH2, …]。残缺帧整批拒绝，不移动任何通道。</summary>
    public void AppendInterleaved(ReadOnlySpan<float> samples)
    {
        int channels = ChannelCount;
        if (samples.Length % channels != 0) throw new ArgumentException("Incomplete interleaved frame.", nameof(samples));
        lock (Gate)
        {
            for (int offset = 0; offset < samples.Length; offset += channels)
            {
                long index = Stores[0].End;
                for (int c = 0; c < channels; c++) Stores[c].Add(samples[offset + c]);
                if (_armed is not { } t) continue;
                float current = samples[offset + _triggerChannel];
                // 边沿允许跨批次、不允许跨缺口。正在收集后触发样本或间隔未满时，忽略新边沿，
                // 但仍更新上一点，避免恢复检测时把不相邻的两个样本误判为边沿。
                if (_edgeIndex is null && (_capture?.TriggerIndex is not long last || index - last >= _rearmDistance) &&
                    float.IsFinite(_previous) && float.IsFinite(current) && (t.Edge == TriggerEdge.Rising
                        ? _previous < t.Level && current >= t.Level : _previous > t.Level && current <= t.Level) &&
                    index - t.Before >= Stores[0].Available.Start)
                    _edgeIndex = index;
                _previous = current;
                if (_edgeIndex is long edge && index - edge == t.After)
                {
                    // 例如边沿 #100、Before=2、After=1：在收到 #101 时复制所有通道的 #98..#101。
                    // 必须在继续处理本批的下一帧之前复制，否则超长批次可能先覆盖前触发历史。
                    _capture = Snapshot(new(edge - t.Before, t.Before + 1 + t.After), edge, _triggerChannel, t);
                    if (_rearmDistance == 0) _armed = null;
                    _edgeIndex = null;
                }
            }
        }
        if (!samples.IsEmpty) SamplesAppended?.Invoke();
    }

    /// <summary>在指定通道（从 0 起）等待一次边沿。所有通道共用同一个捕获窗口；重新布防会清空上次捕获。</summary>
    public void ArmSingle(int channel, SingleTrigger trigger) => ArmTrigger(channel, trigger, 0);

    /// <summary>反复捕获指定通道的有效边沿，每次都收齐全部通道的触发前后样本。
    /// minimumTriggerSpacing 按每路样本数计，限制相邻捕获边沿的最小间隔，避免高频信号反复复制快照。
    /// 等待后触发样本时不接受新边沿；只保留最新完整捕获，不建立事件队列。</summary>
    public void ArmContinuous(int channel, SingleTrigger trigger, int minimumTriggerSpacing)
        => ArmContinuous(channel, trigger, minimumTriggerSpacing, holdoffSamples: 0);

    /// <summary>连续捕获，并在收到了上一帧的最后一个样本后等待指定的样本间隔再接受边沿。
    /// holdoffSamples 与 minimumTriggerSpacing 都按每路样本数计。前者从收齐时算，后者从边沿算；
    /// 两者都满足才接受新边沿。首次捕获不等待；0 表示不额外等待。</summary>
    public void ArmContinuous(int channel, SingleTrigger trigger, int minimumTriggerSpacing, int holdoffSamples)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimumTriggerSpacing);
        ArgumentOutOfRangeException.ThrowIfNegative(holdoffSamples);
        // 边沿在 #100、After=2、释抑=3 时，#102 收齐，最快在 #105 接受新边沿。
        long rearmDistance = Math.Max(minimumTriggerSpacing, (long)trigger.After + holdoffSamples);
        ArmTrigger(channel, trigger, rearmDistance);
    }

    private void ArmTrigger(int channel, SingleTrigger trigger, long rearmDistance)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(channel);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(channel, ChannelCount);
        if (!float.IsFinite(trigger.Level) || !Enum.IsDefined(trigger.Edge) || trigger.Before < 0 || trigger.After < 0
            || (long)trigger.Before + trigger.After + 1 > Capacity) throw new ArgumentOutOfRangeException(nameof(trigger));
        lock (Gate)
        {
            _triggerChannel = channel;
            _rearmDistance = rearmDistance;
            _previous = Stores[channel].TryRead(Stores[channel].End - 1, out var last) ? last : float.NaN;
            _armed = trigger; _edgeIndex = null; _capture = null;
        }
    }
    /// <summary>取消触发等待并清除当前捕获引用。</summary>
    public void CancelSingle() => CancelTrigger();

    /// <summary>取消当前触发任务并清空最新捕获引用，不清空采样历史或调用者已经持有的快照。</summary>
    public void CancelTrigger() { lock (Gate) { _armed = null; _edgeIndex = null; _capture = null; } }
    /// <summary>复制当前保留的全部原始历史，用于独立回看。</summary>
    public FrozenWaveformGroup Freeze() { lock (Gate) return Snapshot(Stores[0].Available, null, null, null); }
    private FrozenWaveformGroup Snapshot(SampleWindow window, long? edge, int? channel, SingleTrigger? settings) =>
        new(Array.ConvertAll(Stores, s => s.Copy(window)), SampleRate, edge, channel, settings);
}

/// <summary>各通道独立拥有同一窗口的原始数据；手动冻结没有触发信息。</summary>
public sealed class FrozenWaveformGroup : WaveformGroup
{
    internal FrozenWaveformGroup(SampleStore[] stores, double rate, long? edge, int? channel, SingleTrigger? settings)
        : base(stores, rate)
    {
        TriggerIndex = edge;
        TriggerChannel = channel;
        TriggerSettings = settings;
        FirstChannel = new(stores[0], rate, edge, settings);
    }
    /// <summary>触发边沿的绝对样本序号，手动冻结时为空。</summary>
    public long? TriggerIndex { get; }
    /// <summary>触发通道的零基下标，手动冻结时为空。</summary>
    public int? TriggerChannel { get; }
    /// <summary>捕获这份快照时使用的触发配置，不随采集端重新布防而改变。手动冻结时为 null。</summary>
    public SingleTrigger? TriggerSettings { get; }
    /// <summary>在选定通道（从 0 起）的不可变快照上量取 A/B；与显示抽稀及通道显隐无关。</summary>
    public CursorMeasurement Measure(SampleCursors cursors, int channel = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(channel);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(channel, ChannelCount);
        return CursorMeasurement.Read(Stores[channel], SampleRate, cursors);
    }

    internal FrozenWaveform FirstChannel { get; }
}
