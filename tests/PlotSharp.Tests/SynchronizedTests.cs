using PlotSharp.Core;
using Xunit;

namespace PlotSharp.Tests;

public sealed class SynchronizedTests
{
    [Fact]
    public void IncompleteFrameIsRejectedWithoutChangingHistory()
    {
        var live = new SynchronizedWaveformBuffer(4, 5, 100);
        live.AppendInterleaved([10, 20, 30, 40]);
        Assert.Throws<ArgumentException>(() => live.AppendInterleaved([1, 2, 3, 4, 5]));
        Assert.Equal(new(0, 1), live.Available);
        float[] values = new float[4]; Assert.True(live.TryReadFrame(0, values));
        Assert.Equal(new float[] { 10, 20, 30, 40 }, values);
        Assert.False(live.TryReadFrame(1, values)); Assert.Equal(40f, values[3]);
        Assert.Throws<ArgumentOutOfRangeException>(() => live.ArmSingle(4, new(0, 1, 1)));
        Assert.Throws<ArgumentException>(() => live.TryReadFrame(0, new float[3]));
    }

    [Fact]
    public void SelectedChannelCapturesAllChannelsAcrossWrapAndLargeBatch()
    {
        var live = new SynchronizedWaveformBuffer(4, 8, 1000);
        float[] Batch(int first, int count) => Enumerable.Range(first, count)
            .SelectMany(i => new float[] { i, -i, i == 9 ? 1.5f : 0, 10 * i }).ToArray();
        live.AppendInterleaved(Batch(0, 9)); live.ArmSingle(2, new(1, 3, 2));
        live.AppendInterleaved(Batch(9, 2)); Assert.Null(live.Capture);
        live.AppendInterleaved(Batch(11, 50));
        var frozen = Assert.IsType<FrozenWaveformGroup>(live.Capture);
        Assert.Equal(2, frozen.TriggerChannel); Assert.Equal(9, frozen.TriggerIndex); Assert.Equal(new(6, 6), frozen.Available);
        float[] values = new float[4];
        for (int i = 6; i <= 11; i++) { Assert.True(frozen.TryReadFrame(i, values)); Assert.Equal(Batch(i, 1), values); }
        Assert.False(live.TryReadFrame(9, values));
    }

    [Fact]
    public void OneChannelGapDoesNotBreakItsNeighborsAndHiddenChannelsDoNotMoveWindow()
    {
        var live = new SynchronizedWaveformBuffer(2, 9, 1);
        live.AppendInterleaved([0, 10, 1, 11, float.NaN, 12, 3, 13]);
        var a = new List<TracePoint>(); var b = new List<TracePoint>();
        Assert.Equal(new(0, 4), live.ProjectChannels(null, 9, 8, [a,b]));
        Assert.Equal(new long[]{0,3}, a.Where(p => p.StartsSegment).Select(p => p.Index));
        Assert.Single(b, p => p.StartsSegment);
        Assert.Equal(new(0, 4), live.ProjectChannels(null, 9, 8, [null,null]));
        Assert.Throws<ArgumentException>(() => live.ProjectChannels(null, 9, 8, [a]));
    }

    [Fact]
    public async Task GroupProjectionIsCoherentDuringWrapAround()
    {
        var live = new SynchronizedWaveformBuffer(4, 263, 1000);
        List<TracePoint>[] lines = [new(), new(), new(), new()];
        var token = TestContext.Current.CancellationToken;
        var writer = Task.Run(() => {
            var data = new float[4 * 31];
            for (int start = 0; start < 30000; start += 31)
            { for (int j = 0; j < data.Length; j++) data[j] = (start + j / 4) * 4 + j % 4; live.AppendInterleaved(data); }
        }, token);
        do
        {
            var w = live.ProjectChannels(null, 250, 12, lines);
            for (int c = 0; c < 4; c++)
            foreach (var p in lines[c]) { Assert.InRange(p.Index, w.Start, w.End - 1); Assert.Equal((float)(4*p.Index+c), p.Value); }
            Assert.All(lines, line => Assert.Equal(lines[0].Count, line.Count));
        } while (!writer.IsCompleted);
        await writer;
        Assert.Equal(250, live.ProjectChannels(null, 250, 12, lines).Count);
    }
}
