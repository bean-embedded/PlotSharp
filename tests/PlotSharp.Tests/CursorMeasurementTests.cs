using PlotSharp.Core;
using Xunit;

namespace PlotSharp.Tests;

public sealed class CursorMeasurementTests
{
    [Fact]
    public void MeasuresOriginalFramesInAWrappedSnapshotEvenAfterWriterOverwritesThem()
    {
        var live = new SynchronizedWaveformBuffer(2, 32, 20_000);
        for (int i = 0; i < 64; i++) live.AppendInterleaved([i, i == 60 ? float.NaN : -i]);
        var snapshot = live.Freeze();
        live.AppendInterleaved(new float[64]);
        Assert.Equal(new(32, 32), snapshot.Available);
        var forward = snapshot.Measure(new(40, 60));
        Assert.Equal(40f, forward.ValueA); Assert.Equal(60f, forward.ValueB);
        Assert.Equal(20d, forward.DeltaValue); Assert.Equal(.001, forward.DeltaSeconds); Assert.Equal(1000d, forward.ReciprocalHz);
        var backward = snapshot.Measure(new(60, 40));
        Assert.Equal(-20d, backward.DeltaValue); Assert.Equal(-.001, backward.DeltaSeconds); Assert.Equal(1000d, backward.ReciprocalHz);
        var gap = snapshot.Measure(new(40, 60), 1);
        Assert.Equal(-40f, gap.ValueA); Assert.Null(gap.ValueB); Assert.Null(gap.DeltaValue); Assert.Equal(.001, gap.DeltaSeconds);
        Assert.Throws<ArgumentOutOfRangeException>(() => snapshot.Measure(default, 2));
    }

    [Fact]
    public void DistinguishesCoincidentUnplacedMissingAndOutOfRangeSamples()
    {
        var live = new WaveformBuffer(3, 20_000);
        live.Append([0, float.PositiveInfinity, 1]);
        var snapshot = live.Freeze();
        var same = snapshot.Measure(new(2, 2));
        Assert.Equal(0d, same.DeltaSeconds); Assert.Equal(0d, same.DeltaValue); Assert.Null(same.ReciprocalHz);
        Assert.Equal(new(0f, null, null), snapshot.Measure(new(0, null)));
        Assert.Equal(new(null, 1f, null), snapshot.Measure(new(long.MinValue, 2)));
        Assert.Equal(new(null, 1f, .00005), snapshot.Measure(new(1, 2)));
    }
}
