using PlotSharp.Avalonia;
using PlotSharp.Core;
using Xunit;

namespace PlotSharp.Tests;

public sealed class RollingEnvelopeTests
{
    [Fact]
    public void ReusesDenseColumnsButFallsBackAcrossGapsAndSparseZoom()
    {
        var group = new SynchronizedWaveformBuffer(1, 256, 1);
        var source = UniformChannelSource.FromChannel(group, 0, 12);
        var cache = new RollingEnvelope();
        group.AppendInterleaved(new float[256]);
        Assert.True(cache.Prepare(source, new(12, 267), 8));
        group.AppendInterleaved([1, 2, float.NaN, 3]);
        Assert.False(cache.Prepare(source, new(16, 271), 8));
        Assert.False(cache.Ready);
        Assert.True(cache.Prepare(source, new(30, 250), 8));
        Assert.False(cache.Prepare(source, new(30, 40), 8));
        group.AppendInterleaved(new float[256]);
        Assert.True(cache.Prepare(source, new(272, 527), 8));
    }
}
