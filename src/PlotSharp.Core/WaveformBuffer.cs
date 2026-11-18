namespace PlotSharp.Core;

public enum TriggerEdge { Rising, Falling }
public readonly record struct SingleTrigger(float Level, int Before, int After, TriggerEdge Edge = TriggerEdge.Rising);

/// <summary>Bounded live history. Append copies the caller's span before returning.</summary>
public sealed class WaveformBuffer : IWaveformSource
{
    private readonly object _gate = new();
    private readonly SampleStore _store;
    private SingleTrigger? _armed;
    private long? _edgeIndex;
    private FrozenWaveform? _capture;
    private float _previous = float.NaN;
    public int Capacity { get; }
    public double SampleRate { get; }
    public SampleWindow Available { get { lock (_gate) return _store.Available; } }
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
                if (_armed is { } t)
                {
                    if (_edgeIndex is null && index - t.Before >= _store.Available.Start &&
                        float.IsFinite(_previous) && float.IsFinite(current) && (t.Edge == TriggerEdge.Rising
                            ? _previous < t.Level && current >= t.Level : _previous > t.Level && current <= t.Level))
                        _edgeIndex = index;

                    if (_edgeIndex is long edge && index - edge == t.After)
                    {
                        _capture = new(_store.Copy(new(edge - t.Before, t.Before + 1 + t.After)), SampleRate, edge);
                        _armed = null;
                        _edgeIndex = null;
                    }
                }
                _previous = current;
            }
        }
    }

    public void ArmSingle(SingleTrigger trigger)
    {
        if (!float.IsFinite(trigger.Level) || !Enum.IsDefined(trigger.Edge) || trigger.Before < 0 || trigger.After < 0
            || (long)trigger.Before + trigger.After + 1 > Capacity) throw new ArgumentOutOfRangeException(nameof(trigger));
        lock (_gate) { _capture = null; _edgeIndex = null; _armed = trigger; }
    }

    public void CancelSingle() { lock (_gate) { _capture = null; _edgeIndex = null; _armed = null; } }

    public FrozenWaveform Freeze()
    {
        lock (_gate) return new(_store.Copy(_store.Available), SampleRate, null);
    }

    public bool TryRead(long index, out float value) { lock (_gate) return _store.TryRead(index, out value); }
    public SampleWindow Project(long? start, int count, int pixelWidth, List<TracePoint> destination)
    { lock (_gate) return _store.Project(start, count, pixelWidth, destination); }
}

/// <summary>An owned, immutable copy. Continued acquisition cannot overwrite it.</summary>
public sealed class FrozenWaveform : IWaveformSource
{
    private readonly SampleStore _store;
    internal FrozenWaveform(SampleStore store, double rate, long? triggerIndex)
        => (_store, SampleRate, TriggerIndex) = (store, rate, triggerIndex);
    public long? TriggerIndex { get; }
    public double SampleRate { get; }
    public SampleWindow Available => _store.Available;
    public bool TryRead(long index, out float value) => _store.TryRead(index, out value);
    public SampleWindow Project(long? start, int count, int pixelWidth, List<TracePoint> destination)
        => _store.Project(start, count, pixelWidth, destination);
}
