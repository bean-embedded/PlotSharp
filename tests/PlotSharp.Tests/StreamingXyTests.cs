using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using PlotSharp.Avalonia;
using PlotSharp.Core;
using Xunit;

namespace PlotSharp.Tests;

public sealed class StreamingXyTests
{
    [Fact]
    public void AtomicBatchOwnsDataAndSnapshotSurvivesOversizeAppend()
    {
        var source = new StreamingXySource(4);
        var all = new AxisRange(-1, 20);
        Assert.Null(source.GetStatistics().RetainedXRange);
        double[] x = [0, 1, 1], y = [10, 11, 12];
        source.Append(x, y);
        x[1] = y[2] = 99;
        Assert.True(source.TryGetNearestSample(1, out var lastDuplicate));
        Assert.Equal(new(1, 12), lastDuplicate);
        source.Append([3], [15], breakBeforeFirst: true);
        Assert.False(source.TryGetNearestSample(2, out _));
        var frozen = source.CaptureRange(new(1, 3));
        Assert.Equal(new SourceStatistics(4, 4, 0, (0, 3)), frozen.Statistics);
        Assert.Equal(3, frozen.Samples.Count);
        Assert.True(frozen.Samples[2].BreakBefore);

        Assert.Throws<ArgumentException>(() => source.Append([3, 8, 7, 9, 10, 11], new double[6]));
        Assert.Throws<ArgumentException>(() => source.Append([2], [20]));
        Assert.Throws<ArgumentException>(() => source.Append([4], []));
        Assert.Throws<ArgumentException>(() => source.Append([new(4, 5), new(double.NaN, 5)]));
        source.Append(Array.Empty<XySample>());
        Assert.Equal(frozen.Statistics, source.GetStatistics());

        XySample[] burst = [new(3, 4), new(4, 4), new(5, 5), new(6, 6), new(7, double.NaN), new(8, 8, true)];
        source.Append(burst);
        burst[5] = new(800, 999);
        var full = source.CaptureRange(all);
        Assert.Equal(new SourceStatistics(10, 4, 6, (5, 8)), full.Statistics);
        Assert.Equal(new(8, 8, true), full.Samples[3]);
        Assert.False(source.TryGetNearestSample(7.5, out _));
        Assert.Equal(new(1, 12), frozen.Samples[1]);
        Assert.Equal(0, source.CaptureRange(new(-10, -5)).Samples.Count);
    }

    [Fact]
    public async Task CapturesAndStatisticsRemainConsistentAcrossConcurrentWraps()
    {
        var source = new StreamingXySource(29);
        var all = new AxisRange(-1, 50000);
        using var start = new Barrier(2);
        var writer = Task.Run(() =>
        {
            start.SignalAndWait(TestContext.Current.CancellationToken);
            var batch = new XySample[10];
            for (int i = 0; i < 5000; i += batch.Length)
            {
                for (int j = 0; j < batch.Length; j++) batch[j] = new(i + j, -(i + j));
                source.Append(batch);
            }
        }, TestContext.Current.CancellationToken);
        start.SignalAndWait(TestContext.Current.CancellationToken);
        do
        {
            var capture = source.CaptureRange(all);
            var stats = capture.Statistics;
            Assert.Equal(0, stats.TotalAccepted % 10);
            Assert.Equal(stats.RetainedCount, capture.Samples.Count);
            Assert.Equal(stats.TotalAccepted, stats.RetainedCount + stats.EvictedCount);
            for (int i = 0; i < capture.Samples.Count; i++)
            {
                double sequence = stats.EvictedCount + i;
                Assert.Equal(new(sequence, -sequence), capture.Samples[i]);
            }
        } while (!writer.IsCompleted);
        await writer;
        Assert.Equal(5000, source.GetStatistics().TotalAccepted);
    }

    [AvaloniaFact]
    public async Task FollowingUsesVisibleLiveTailsAndRebindsAfterDetach()
    {
        var a = new StreamingXySource(4);
        var b = new StreamingXySource(4);
        var view = new PlotView();
        var first = new LineSeries(a);
        var second = new LineSeries(b);
        view.Series = [first, second, new(new StaticXySource([100], [7]))];
        var window = new Window { Content = view, Width = 600, Height = 300 };
        try
        {
            view.SetViewRange(new(new(0, 1), new(-2, 3)));
            a.Append([2], [3]);
            view.FollowLatest(4);
            Assert.Equal(new(-2, 2), view.ViewRange.X); // 挂载之前也可读取刚设置的视口。
            window.Show();
            await Task.Run(() => { a.Append([8], [0]); b.Append([10], [0]); });
            await At(10);
            Assert.Equal(new(-2, 3), view.ViewRange.Y);
            second.IsVisible = false;
            await At(8);
            first.IsVisible = false;
            b.Append([12], [5]);
            Assert.Equal(8, view.ViewRange.X.Max);
            second.IsVisible = true;
            await At(12);
            window.Content = null;
            b.Append([16], [2]);
            window.Content = view;
            await At(16);
            second.Source = a;
            await At(8);
            view.SetXRange(new(0, 5));
            Assert.False(view.IsFollowing);
            async Task At(double right)
            {
                var time = System.Diagnostics.Stopwatch.StartNew();
                while (view.ViewRange.X != new AxisRange(right - 4, right))
                {
                    Assert.True(time.Elapsed < TimeSpan.FromSeconds(5));
                    using var frame = window.CaptureRenderedFrame();
                    await Task.Delay(15, TestContext.Current.CancellationToken);
                }
            }
        }
        finally { window.Close(); }
    }
}
