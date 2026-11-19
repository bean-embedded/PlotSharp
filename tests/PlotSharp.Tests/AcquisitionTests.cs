using PlotSharp.Core;
using Xunit;

namespace PlotSharp.Tests;

public sealed class AcquisitionTests
{
    [Fact]
    public void HistoryWrapsWhileFrozenDataKeepsItsValuesAndIndices()
    {
        var live = new WaveformBuffer(5, 1000);
        live.Append([0, 1, 2, 3, 4, 5, 6]);
        var frozen = live.Freeze(); live.Append([7, 8, 9, 10, 11]);
        Assert.Equal(new(2, 5), frozen.Available);
        Assert.Equal(new(7, 5), live.Available);
        Assert.False(live.TryRead(6, out _)); Assert.False(frozen.TryRead(7, out _));
        Assert.True(frozen.TryRead(6, out var v)); Assert.Equal(6f, v);
    }

    [Theory]
    [InlineData(TriggerEdge.Rising, 1f)]
    [InlineData(TriggerEdge.Falling, -1f)]
    public void SingleDetectsBlockBoundaryAndOwnsExactPreAndPostHistory(TriggerEdge edge, float sign)
    {
        var live = new WaveformBuffer(8, 1000);
        live.Append([0, 0, 0, 0, 0, 0]);
        var settings = new SingleTrigger(sign, 3, 2, edge);
        live.ArmSingle(settings);
        live.Append([sign]); Assert.Null(live.Capture);
        live.Append([0, 0, 2, 2, 2, 2, 2, 2, 2, 2, 2]);
        var frozen = Assert.IsType<FrozenWaveform>(live.Capture);
        Assert.Equal(6, frozen.TriggerIndex); Assert.Equal(new(3, 6), frozen.Available);
        Assert.True(frozen.TryRead(6, out var value)); Assert.Equal(sign, value);
        live.ArmSingle(new(2 * sign, 0, 0, edge));
        Assert.Equal(settings, frozen.TriggerSettings);
        Assert.Null(live.Freeze().TriggerSettings);
    }

    [Fact]
    public void GapOrMissingPrehistoryCannotFireAndCancelClearsPendingPosttrigger()
    {
        var live = new WaveformBuffer(12, 1);
        live.ArmSingle(new(1, 2, 1));
        live.Append([0, 2, float.NaN, 3, 4]); Assert.Null(live.Capture);
        live.Append([0, 2]); live.CancelSingle(); live.Append([2]); Assert.Null(live.Capture);
        live.ArmSingle(new(1, 0, 0)); live.Append([0, 1]);
        Assert.Equal(9, live.Capture!.TriggerIndex); Assert.Equal(1, live.Capture.Available.Count);
    }

    [Fact]
    public void InvalidInputsFailAndEmptyFrameClearsOldOutput()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WaveformBuffer(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WaveformBuffer(1, double.NaN));
        var live = new WaveformBuffer(16, 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => live.ArmSingle(new(1, int.MaxValue, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => live.ArmSingle(new(float.NaN, 0, 1)));
        var points = new List<TracePoint> { default };
        Assert.Equal(default, live.Freeze().Project(null, 100, 5, points)); Assert.Empty(points);
        Assert.Throws<ArgumentOutOfRangeException>(() => live.Project(null, 0, 5, points));
    }

    [Fact]
    public async Task ConcurrentProjectionNeverMixesGenerations()
    {
        var live = new WaveformBuffer(511, 10); var points = new List<TracePoint>();
        var producer = Task.Run(() => { var b = new float[23]; for (int n = 0; n < 60_000; n += b.Length)
        { for (int j = 0; j < b.Length; j++) b[j] = n + j; live.Append(b); } }, TestContext.Current.CancellationToken);
        do
        {
            var w = live.Project(null, 500, 21, points);
            foreach (var p in points) { Assert.InRange(p.Index, w.Start, w.End - 1); Assert.Equal((float)p.Index, p.Value); }
        } while (!producer.IsCompleted);
        await producer;
    }
}
