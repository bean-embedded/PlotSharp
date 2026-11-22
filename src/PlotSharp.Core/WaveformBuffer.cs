namespace PlotSharp.Core;

/// <summary>触发电平的穿越方向。</summary>
public enum TriggerEdge
{
    /// <summary>上升沿。</summary>
    Rising,
    /// <summary>下降沿。</summary>
    Falling,
}
/// <summary>单次边沿触发配置。Before、After 都以样本数计，且都不含触发点本身。</summary>
public readonly record struct SingleTrigger(float Level, int Before, int After, TriggerEdge Edge = TriggerEdge.Rising);

/// <summary>固定容量的实时历史。Append 会在返回前复制整批样本，调用方随后可复用自己的缓冲区。</summary>
public sealed class WaveformBuffer : IWaveformUpdateSource
{
    // 单通道入口复用同一采集引擎；已有调用者不需要改写数据格式和触发配置。
    private readonly SynchronizedWaveformBuffer _group;
    /// <inheritdoc />
    public event Action? SamplesAppended { add => _group.SamplesAppended += value; remove => _group.SamplesAppended -= value; }
    /// <summary>每路最多保留的原始点数。</summary>
    public int Capacity => _group.Capacity;
    /// <inheritdoc/>
    public double SampleRate => _group.SampleRate;
    /// <inheritdoc/>
    public SampleWindow Available => _group.Available;
    /// <summary>最近完成的触发快照，等待期间可能为空。</summary>
    public FrozenWaveform? Capture => _group.Capture?.FirstChannel;

    /// <summary>按每路容量和每秒采样数创建单通道缓冲。</summary>
    public WaveformBuffer(int capacity, double sampleRate) => _group = new(1, capacity, sampleRate);
    /// <summary>按采样先后追加并复制一批等间隔值，非有限值表示缺样。</summary>
    public void Append(ReadOnlySpan<float> samples) => _group.AppendInterleaved(samples);
    /// <summary>等待一次符合给定配置的边沿并保存捕获。</summary>
    public void ArmSingle(SingleTrigger trigger) => _group.ArmSingle(0, trigger);
    /// <summary>取消触发等待并清除当前捕获引用。</summary>
    public void CancelSingle() => _group.CancelSingle();
    /// <summary>复制当前保留的全部原始历史，用于独立回看。</summary>
    public FrozenWaveform Freeze() => _group.Freeze().FirstChannel;
    /// <inheritdoc/>
    public bool TryRead(long index, out float value) => _group.TryRead(index, out value);
    /// <inheritdoc/>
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
    /// <inheritdoc/>
    public double SampleRate { get; }
    /// <inheritdoc/>
    public SampleWindow Available => _store.Available;
    /// <summary>直接从单通道快照读取 A/B，不从显示折线插值。</summary>
    public CursorMeasurement Measure(SampleCursors cursors) => CursorMeasurement.Read(_store, SampleRate, cursors);
    /// <inheritdoc/>
    public bool TryRead(long index, out float value) => _store.TryRead(index, out value);
    /// <inheritdoc/>
    public SampleWindow Project(long? start, int count, int pixelWidth, List<TracePoint> destination)
        => _store.Project(start, count, pixelWidth, destination);
}
