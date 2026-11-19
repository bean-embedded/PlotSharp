using System.Diagnostics;
using PlotSharp.Core;
using PlotSharp.Demo.Stress;
using Xunit;

namespace PlotSharp.Tests;

public sealed class StressResultTests
{
    private static long T(int ms) => ms * Stopwatch.Frequency / 1000;
    private static Batch Block(int start, int ready) => new(start, start + 10, T(ready - 1), T(ready), T(ready + 1));
    private static RecordedFrame Frame(int start, int end, int at, double cost = 2) =>
        new(new SampleWindow(start, end - start), T(at), cost, 1920, 1080);

    [Fact]
    public void MergedBatchesKeepIndependentLatenciesAndDrainDoesNotChangeSteadyStats()
    {
        var feed = new Feed(T(100), T(200), [Block(1000, 110), Block(1010, 120), Block(1020, 150), Block(1030, 180)]);
        var r = StressResult.Measure(feed, [Frame(940, 1000, 102), Frame(960, 1020, 135),
            Frame(970, 1030, 160), Frame(980, 1040, 215, 90)]);
        Assert.Equal(400d, r.SamplesPerSecondPerChannel, 4);
        Assert.Equal(4, r.CoveredBatches); Assert.Equal(1, r.CoalescedBatches);
        Assert.Equal(0, r.OverwrittenBeforeRecord); Assert.Equal(0, r.UnobservedAtEnd);
        // 四个延迟分别为 25、15、10、35。末批在停止采集后才进窗口，延迟仍要记账。
        Assert.Equal(new Distribution(4, 15, 35, 35), r.ReadyToRecordMs);
        Assert.Equal(new Distribution(2, 2, 2, 2), r.UiRecordMs);
        Assert.Equal(new Distribution(1, 25, 25, 25), r.UpdateIntervalMs);
        Assert.Equal(40, r.LongestWithoutUpdateMs); // 从最后一帧至采集结束的等待不能漏掉。
    }

    [Fact]
    public void StageTimesUseOnlyObservedAdvancingSteadyFrames()
    {
        var feed = new Feed(T(0), T(60), [Block(0, 5), Block(10, 25), Block(20, 55)]);
        var r = StressResult.Measure(feed, [Frame(0, 10, 20) with { LockedProjectionMs = 3, GeometryRecordMs = .5 },
            Frame(0, 20, 40), // 没采到的阶段不是 0 ms。
            Frame(0, 30, 70) with { LockedProjectionMs = 99, GeometryRecordMs = 80 }]);
        Assert.Equal(new Distribution(1, 3, 3, 3), r.LockedProjectionMs);
        Assert.Equal(new Distribution(1, .5, .5, .5), r.GeometryRecordMs);
    }

    [Fact]
    public void RequestsDoNotInventWaitForPiggybackedOrLayoutDrivenBatches()
    {
        var feed = new Feed(T(0), T(100), [Block(0, 5), Block(10, 20), Block(20, 45), Block(30, 85)]);
        var r = StressResult.Measure(feed, [Frame(0, 20, 30) with { Requested = T(15), RenderBegin = T(24) },
            Frame(0, 30, 60), Frame(0, 40, 110) with { Requested = T(90), RenderBegin = T(105) }]);
        Assert.Equal(1, r.CoveredAfterRequest);
        Assert.Equal(1, r.CoveredWithoutRequest);
        Assert.Equal(new Distribution(2, 4, 9, 9), r.WrittenToRequestMs);
        Assert.Equal(new Distribution(1, 9, 9, 9), r.RequestToRenderMs); // 末批可计批延迟，不是稳态帧。
    }

    [Fact]
    public void PartialOrExpiredBatchIsNotCountedAsVisibleAndUnseenTailIsSeparate()
    {
        var feed = new Feed(T(0), T(100), [Block(0, 1), Block(10, 20), Block(20, 40), Block(30, 60)]);
        var r = StressResult.Measure(feed, [Frame(13, 30, 55)]);
        Assert.Equal(1, r.CoveredBatches); Assert.Equal(2, r.OverwrittenBeforeRecord);
        Assert.Equal(1, r.UnobservedAtEnd); Assert.Equal(0, r.CoalescedBatches);
        Assert.Equal(15, r.ReadyToRecordMs!.P95); Assert.Null(r.UpdateIntervalMs);
    }

    [Fact]
    public void NoRenderingMeansMissingTimingsNotZeroLatency()
    {
        var r = StressResult.Measure(new(T(0), T(75), [Block(0, 50)]), []);
        Assert.Null(r.ReadyToRecordMs); Assert.Null(r.UiRecordMs); Assert.Null(r.UpdateIntervalMs);
        Assert.Equal(1, r.UnobservedAtEnd); Assert.Equal(75, r.LongestWithoutUpdateMs);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("121")]
    [InlineData("abc")]
    public void RejectsUnboundedOrInvalidDuration(string value) =>
        Assert.Throws<ArgumentException>(() => StressOptions.Parse(["--stress", "--seconds", value]));
}
