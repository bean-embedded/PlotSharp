namespace PlotSharp.Core;

public enum TriggerEdge { Rising, Falling }
/// <summary>单次边沿触发配置。Before、After 都以样本数计，且都不含触发点本身。</summary>
public readonly record struct SingleTrigger(float Level, int Before, int After, TriggerEdge Edge = TriggerEdge.Rising);

/// <summary>固定容量的实时历史。Append 会在返回前复制整批样本，调用方随后可复用自己的缓冲区。</summary>
public sealed class WaveformBuffer : IWaveformSource
{
    // 写入、实时查询和复制快照共用这把锁，读者不会看到写了一半的批次；大批写入或冻结也可能让读者等待。
    private readonly object _gate = new();
    private readonly SampleStore _store;
    private SingleTrigger? _armed;
    private long? _edgeIndex;
    private FrozenWaveform? _capture;
    private float _previous = float.NaN;
    public int Capacity { get; }
    public double SampleRate { get; }
    public SampleWindow Available { get { lock (_gate) return _store.Available; } }
    /// <summary>最近一次完成的单次捕获。等待边沿或等待后续样本时为 null；重新布防或取消会清空它。</summary>
    public FrozenWaveform? Capture { get { lock (_gate) return _capture; } }

    public WaveformBuffer(int capacity, double sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        if (!double.IsFinite(sampleRate) || sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        Capacity = capacity;
        SampleRate = sampleRate;
        _store = new SampleStore(capacity);
    }

    public void Append(ReadOnlySpan<float> samples)
    {
        lock (_gate)
        {
            foreach (float current in samples)
            {
                long index = _store.End;
                _store.Add(current);
                // 状态分两步：先找到边沿并记住序号，再收齐边沿之后的样本；等待期间不接受第二个边沿。
                if (_armed is { } t)
                {
                    // _previous 跨 Append 保留：边沿可能落在两批数据的接缝。两点必须都有效，且前触发历史足够。
                    if (_edgeIndex is null && index - t.Before >= _store.Available.Start &&
                        float.IsFinite(_previous) && float.IsFinite(current) && (t.Edge == TriggerEdge.Rising
                            ? _previous < t.Level && current >= t.Level : _previous > t.Level && current <= t.Level))
                        _edgeIndex = index;

                    if (_edgeIndex is long edge && index - edge == t.After)
                    {
                        // 例如边沿 #100、Before=2、After=1：收到 #101 时复制 #98..#101，共 4 点。
                        _capture = new(_store.Copy(new(edge - t.Before, t.Before + 1 + t.After)), SampleRate, edge);
                        _armed = null;
                        _edgeIndex = null;
                    }
                }
                _previous = current;
            }
        }
    }

    /// <summary>开始等待下一次符合条件的边沿；捕获窗口必须能完整装入环形历史。</summary>
    public void ArmSingle(SingleTrigger trigger)
    {
        if (!float.IsFinite(trigger.Level) || !Enum.IsDefined(trigger.Edge) || trigger.Before < 0 || trigger.After < 0
            || (long)trigger.Before + trigger.After + 1 > Capacity) throw new ArgumentOutOfRangeException(nameof(trigger));
        lock (_gate) { _capture = null; _edgeIndex = null; _armed = trigger; }
    }

    public void CancelSingle() { lock (_gate) { _capture = null; _edgeIndex = null; _armed = null; } }

    /// <summary>手动冻结当前仍保留的全部数据，不会停止采集，也不会等待触发。</summary>
    public FrozenWaveform Freeze()
    {
        lock (_gate) return new(_store.Copy(_store.Available), SampleRate, null);
    }

    public bool TryRead(long index, out float value) { lock (_gate) return _store.TryRead(index, out value); }
    public SampleWindow Project(long? start, int count, int pixelWidth, List<TracePoint> destination)
    { lock (_gate) return _store.Project(start, count, pixelWidth, destination); }
}

/// <summary>独立持有数据的只读快照。后台继续写入实时缓冲，不会覆盖这里的值。</summary>
public sealed class FrozenWaveform : IWaveformSource
{
    private readonly SampleStore _store;
    internal FrozenWaveform(SampleStore store, double rate, long? triggerIndex)
        => (_store, SampleRate, TriggerIndex) = (store, rate, triggerIndex);
    /// <summary>触发点在原始采集中的绝对序号；手动冻结时为 null。</summary>
    public long? TriggerIndex { get; }
    public double SampleRate { get; }
    public SampleWindow Available => _store.Available;
    public bool TryRead(long index, out float value) => _store.TryRead(index, out value);
    public SampleWindow Project(long? start, int count, int pixelWidth, List<TracePoint> destination)
        => _store.Project(start, count, pixelWidth, destination);
}
