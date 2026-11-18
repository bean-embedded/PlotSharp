namespace PlotSharp.Core;

/// <summary>Half-open interval of absolute sample indices.</summary>
public readonly record struct SampleWindow(long Start, int Count)
{
    public long End => Start + Count;
}

public readonly record struct TracePoint(long Index, float Value, bool StartsSegment);

/// <summary>Uniformly sampled waveform. Non-finite values denote missing data.</summary>
public interface IWaveformSource
{
    double SampleRate { get; }
    SampleWindow Available { get; }
    bool TryRead(long index, out float value);

    /// <summary>Replaces destination with chronologically ordered points. Null start follows the tail.
    /// The returned window and points always describe the same read, even during acquisition.</summary>
    SampleWindow Project(long? start, int count, int pixelWidth, List<TracePoint> destination);
}
