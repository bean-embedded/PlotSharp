using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using PlotSharp.Avalonia;
using PlotSharp.Core;
using Xunit;

namespace PlotSharp.Tests;

public sealed class UniformChannelTests
{
    [Theory]
    [InlineData(3.75, -10)]
    [InlineData(10000, 1000000000000000)]
    public void WrappedAndFrozenReadsMatchStaticXy(double rate, double origin)
    {
        const int count = 2137, capacity = 1103;
        var group = new SynchronizedWaveformBuffer(2, capacity, rate);
        var input = new float[count * 2];
        for (int i = 0; i < count; i++)
            input[2*i + 1] = i % 173 == 0 ? float.NaN : i % 61;
        group.AppendInterleaved(input);
        var frozen = UniformChannelSource.FromChannel(group.Freeze(), 1, origin);
        var live = UniformChannelSource.FromChannel(group, 1, origin);
        var reference = new StaticXySource(Enumerable.Range(count-capacity, capacity)
            .Select(i => new XySample(origin + i / rate, input[2*i + 1])).ToArray());
        var wanted = new List<XySample>();
        var actual = new List<XySample>();
        foreach (var source in new[] { live, frozen })
        {
            Assert.Equal(reference.Extent, source.Extent);
            foreach (var width in new[] { 1, 3, 32, 1920 })
            foreach (var range in new[] { new AxisRange(reference[0].X - 2, reference[^1].X + 2),
                new AxisRange(origin - 2, origin - 1), new AxisRange(reference[0].X, reference[^1].X + 1) })
            {
                source.Project(range, width, actual);
                reference.Project(range, width, wanted);
                Assert.Equal<XySample>(wanted, actual);
            }
            for (int i = 0; i < reference.Count; i++)
            {
                double x = reference[i].X + (i % 2 == 0 ? 0 : .5 / rate);
                bool hit = reference.TryGetNearestSample(x, out var expected);
                Assert.Equal(hit, source.TryGetNearestSample(x, out var point));
                if (hit) Assert.Equal(expected, point);
            }
        }
        group.AppendInterleaved(new float[capacity * 8]);
        Assert.True(frozen.TryGetNearestSample(reference[0].X, out _));
        Assert.False(live.TryGetNearestSample(reference[0].X, out _));
    }

    [AvaloniaFact]
    public async Task RenderProjectsWholeBatchesAndFollowsOnlyLiveSources()
    {
        var group = new SynchronizedWaveformBuffer(2, 32, 1);
        group.AppendInterleaved([0, 0]);
        var a = UniformChannelSource.FromChannel(group, 0);
        var b = UniformChannelSource.FromChannel(group, 1);
        var snapshot = UniformChannelSource.FromChannel(group.Freeze(), 0, 100000);
        var plot = new PlotView { Series = [new(a), new(snapshot), new(b)] };
        var window = new Window { Content = plot, Width = 400, Height = 300 };
        try
        {
            plot.FollowLatest(5);
            window.Show();
            var writes = Task.Run(() =>
            {
                for (int i = 1; i <= 10000; i++) group.AppendInterleaved([(float)i, -i]);
            }, TestContext.Current.CancellationToken);
            do
            {
                plot.ProjectUniformGroups(new(-1, 12000), 8192);
                var first = plot.UniformTrace(a);
                var second = plot.UniformTrace(b);
                Assert.NotEmpty(first);
                Assert.Equal(first.Count, second.Count);
                for (int i = 0; i < first.Count; i++)
                    Assert.Equal(first[i] with { Y = -first[i].Y }, second[i]);
            } while (!writes.IsCompleted);
            await writes;
            for (int i = 0; i < 100 && plot.ViewRange.X.Max != 10000; i++)
            {
                using var frame = window.CaptureRenderedFrame();
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
            Assert.Equal(new(9995, 10000), plot.ViewRange.X);
        }
        finally { window.Close(); }
    }
}
