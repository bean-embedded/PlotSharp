namespace PlotSharp.Core;

public enum TriggerEdge { Rising, Falling }
/// <summary>单次边沿触发配置。Before、After 都以样本数计，且都不含触发点本身。</summary>
public readonly record struct SingleTrigger(float Level, int Before, int After, TriggerEdge Edge = TriggerEdge.Rising);

/// <summary>固定容量的实时历史。Append 会在返回前复制整批样本，调用方随后可复用自己的缓冲区。</summary>
public sealed class WaveformBuffer : IWaveformUpdateSource
{
    // 单通道入口复用同一采集引擎；已有调用者不需要改写数据格式和触发配置。
    private readonly SynchronizedWaveformBuffer _group;
    /// <inheritdoc />
    public event Action? SamplesAppended { add => _group.SamplesAppended += value; remove => _group.SamplesAppended -= value; }
    public int Capacity => _group.Capacity;
    public double SampleRate => _group.SampleRate;
    public SampleWindow Available => _group.Available;
    public FrozenWaveform? Capture => _group.Capture?.FirstChannel;

    public WaveformBuffer(int capacity, double sampleRate) => _group = new(1, capacity, sampleRate);
    public void Append(ReadOnlySpan<float> samples) => _group.AppendInterleaved(samples);
    public void ArmSingle(SingleTrigger trigger) => _group.ArmSingle(0, trigger);
    public void CancelSingle() => _group.CancelSingle();
    public FrozenWaveform Freeze() => _group.Freeze().FirstChannel;
    public bool TryRead(long index, out float value) => _group.TryRead(index, out value);
    public SampleWindow Project(long? start, int count, int pixelWidth, List<TracePoint> destination)
        => _group.Project(start, count, pixelWidth, destination);
}

/// <summary>独立持有数据的只读快照。后台继续写入实时缓冲，不会覆盖这里的值。</summary>
public sealed class FrozenWaveform : IWaveformSource
{
    private readonly SampleStore _store;
    internal FrozenWaveform(SampleStore store, double rate, long? triggerIndex, SingleTrigger? settings)
        => (_store, SampleRate, TriggerIndex, TriggerSettings) = (store, rate, triggerIndex, settings);
    /// <summary>触发点在原始采集中的绝对序号；手动冻结时为 null。</summary>
    public long? TriggerIndex { get; }
    /// <summary>捕获时的触发配置。手动冻结时为 null。</summary>
    public SingleTrigger? TriggerSettings { get; }
    public double SampleRate { get; }
    public SampleWindow Available => _store.Available;
    /// <summary>直接从单通道快照读取 A/B，不从显示折线插值。</summary>
    public CursorMeasurement Measure(SampleCursors cursors) => CursorMeasurement.Read(_store, SampleRate, cursors);
    public bool TryRead(long index, out float value) => _store.TryRead(index, out value);
    public SampleWindow Project(long? start, int count, int pixelWidth, List<TracePoint> destination)
        => _store.Project(start, count, pixelWidth, destination);
}
